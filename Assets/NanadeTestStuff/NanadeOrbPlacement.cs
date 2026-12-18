using System.Collections;
using System.Collections.Generic;
using Meta.XR;
using Meta.XR.MRUtilityKit.BuildingBlocks;
using Oculus.Interaction;
using UnityEngine;

namespace NanadeTestStuff
{
    public sealed class NanadeOrbPlacement : SpaceLocator
    {
        [Min(0f)] public float startupHoverHeight = 0.3f;
        [Min(0f)] public float tableSurfaceClearance = 0.01f;
        [Min(0.01f)] public float transitionDuration = 0.65f;

        [Header("Hand nudge")]
        [Min(0.01f)] public float handNudgeRadius = 0.045f;
        [Min(0f)] public float punchSpeedThreshold = 1.2f;
        [Min(0f)] public float punchDistancePerSpeed = 0.6f;
        [Min(0f)] public float punchMaxDistance = 1.5f;
        [Min(0.01f)] public float punchTravelSpeed = 1f;
        [Min(0.01f)] public float punchOutDuration = 0.3f;
        [Min(0f)] public float punchArmLength = 0.7f;

        private const float StartupLocateRetryInterval = 0.25f;
        private const float StartupLocateTimeout = 15f;
        private const int TableScanColumns = 5;
        private const int TableScanRows = 5;
        private const int TableMinimumSamples = 3;
        private const float TableScanHalfExtent = 0.5f;
        private const float TablePlaneTolerance = 0.06f;
        private const float TableFootprintPadding = 0.25f;
        private const float HandVelocitySmoothTime = 0.05f;

        [Header("FOV follow")]
        [Min(0f)] public float followLookAheadDistance = 0.9f;
        [Min(0f)] public float followSideOffset = 0.04f;
        [Min(0f)] public float maxFollowDistance = 0.45f;
        [Min(0.01f)] public float followSmoothTime = 0.8f;
        [Min(0.01f)] public float followMaxSpeed = 0.5f;

        [Header("Idle float")]
        [Min(0f)] public float idleFloatRadius = 0.0125f;
        [Min(0.1f)] public float idleFloatPeriod = 5f;

        private const float FovFollowStartMargin = 0.22f;
        private const float FovFollowStopMargin = 0.32f;

        private PlaceWithAnchor placeWithAnchor;
        private Grabbable grabbable;
        private NanadeOrbController orbController;
        private EnvironmentRaycastManager environmentRaycastManager;
        private OVRSkeleton[] handSkeletons;
        private OVRHand[] ovrHands;
        private OVRCameraRig cameraRig;
        private readonly Dictionary<Transform, Vector3> previousBonePositions = new();
        private readonly Dictionary<Transform, Vector3> smoothedBoneVelocities = new();
        private Camera facingCamera;
        private Pose targetPose;
        private Vector3 surfacePointInReference;
        private Vector3 surfaceNormalInReference;
        private Transform surfaceReferenceTransform;
        private Vector3 startPosition;
        private Vector3 currentRestPosition;
        private Vector3 followTargetPosition;
        private Vector3 followVelocity;
        private Vector3 appliedFloatOffset;
        private bool isPunchActive;
        private bool punchReturns;
        // Re-armed only after the hand leaves the orb, so a return into the hand can't relaunch it.
        private bool launchArmed = true;
        private float punchElapsed;
        private float punchOutTime;
        private Vector3 punchOrigin;
        private Vector3 punchTarget;
        private float transitionElapsed;
        private float floatBlend;
        private bool hasLocatedSurface;
        private bool hasSurfaceReference;
        private bool hasUserGrabbed;
        private bool isTransitioning;
        private bool isFollowingUser;
        private bool isChasingFov;
        private bool isSettlingFov;
        private bool wasThinking;
        private bool skipNextFollowFrame;

        private void Awake()
        {
            placeWithAnchor = GetComponent<PlaceWithAnchor>();
            grabbable = GetComponent<Grabbable>();
            orbController = GetComponent<NanadeOrbController>();
            environmentRaycastManager = FindAnyObjectByType<EnvironmentRaycastManager>();
            currentRestPosition = transform.position;
            EnsureHandReferences();
            if (placeWithAnchor == null || grabbable == null)
            {
                Debug.LogError(
                    "[Orb placement] PlaceWithAnchor and Grabbable are required.",
                    this);
                enabled = false;
                return;
            }

            PreferredSurfaceOrientation = SpaceLocator.SurfaceOrientation.HorizontalFaceUp;
            UseCustomSize = true;
            CustomSize = Vector3.one * 0.05f;
            GrabAndLocate grabAndLocate = GetComponent<GrabAndLocate>();
            if (grabAndLocate != null)
            {
                PreferredSurfaceOrientation = grabAndLocate.PreferredSurfaceOrientation;
                UseCustomSize = grabAndLocate.UseCustomSize;
                CustomSize = grabAndLocate.CustomSize;
            }

            StartCoroutine(LocateAtStartup());
        }

        protected override float MaxRaycastDistance => 3f;

        protected override Ray GetRaycastRay()
        {
            // World-down, not the orb's own up: a grab-rotated orb must still find the table beneath it.
            Vector3 origin = transform.position + Vector3.up * 1.5f;
            return new Ray(origin, Vector3.down);
        }

        private IEnumerator LocateAtStartup()
        {
            yield return null;
            float elapsed = 0f;
            while (elapsed < StartupLocateTimeout)
            {
                if (hasLocatedSurface || hasUserGrabbed || grabbable.SelectingPointsCount > 0)
                {
                    yield break;
                }

                if (TryLocateSpace(out Pose surfacePose))
                {
                    TryPlaceAtStartup(surfacePose);
                    yield break;
                }

                yield return new WaitForSecondsRealtime(StartupLocateRetryInterval);
                elapsed += StartupLocateRetryInterval;
            }

            if (!hasLocatedSurface && !hasUserGrabbed)
            {
                Debug.LogWarning(
                    "[Orb placement] No table was found at startup; place the orb on a table to anchor it.",
                    this);
            }
        }

        private bool TryPlaceAtStartup(Pose surfacePose)
        {
            if (hasLocatedSurface || hasUserGrabbed || grabbable.SelectingPointsCount > 0)
            {
                return false;
            }

            Vector3 startupPosition = surfacePose.position
                + surfacePose.up * Mathf.Max(0f, startupHoverHeight);
            BeginPlacement(surfacePose, startupPosition);
            return true;
        }

        internal float GetCurrentHeightAboveSurfaceInLocalSpace(Transform localSpace)
        {
            Vector3 surfaceNormal;
            float heightAboveSurface;
            if (hasLocatedSurface)
            {
                Vector3 surfacePoint = surfaceReferenceTransform != null
                    ? surfaceReferenceTransform.TransformPoint(surfacePointInReference)
                    : surfacePointInReference;
                surfaceNormal = surfaceReferenceTransform != null
                    ? surfaceReferenceTransform.TransformDirection(surfaceNormalInReference).normalized
                    : surfaceNormalInReference.normalized;
                heightAboveSurface = Mathf.Max(
                    0f,
                    Vector3.Dot(transform.position - surfacePoint, surfaceNormal));
            }
            else
            {
                surfaceNormal = Vector3.up;
                heightAboveSurface = Mathf.Max(0f, transform.position.y);
            }

            Vector3 heightVector = surfaceNormal * heightAboveSurface;
            return localSpace != null
                ? localSpace.InverseTransformVector(heightVector).magnitude
                : heightAboveSurface;
        }

        private void LateUpdate()
        {
            if (!isFollowingUser || isTransitioning)
            {
                return;
            }

            if (grabbable.SelectingPointsCount > 0)
            {
                isChasingFov = false;
                isSettlingFov = false;
                followVelocity = Vector3.zero;
                appliedFloatOffset = Vector3.zero;
                floatBlend = 0f;
                ResetNudgeState();
                return;
            }

            transform.position -= appliedFloatOffset;
            appliedFloatOffset = Vector3.zero;

            if (skipNextFollowFrame)
            {
                skipNextFollowFrame = false;
                return;
            }

            CacheSurfaceReference();
            bool isThinking = orbController != null
                && orbController.State == NanadeOrbState.Thinking;
            if (isThinking)
            {
                ResetNudgeState();
                if (!wasThinking)
                {
                    followVelocity = Vector3.zero;
                }

                wasThinking = true;
                isChasingFov = false;
                isSettlingFov = false;
                floatBlend = 0f;
                followTargetPosition = GetAnchorCenterPosition();
                transform.position = Vector3.SmoothDamp(
                    transform.position,
                    followTargetPosition,
                    ref followVelocity,
                    Mathf.Max(followSmoothTime, 0.01f),
                    Mathf.Max(followMaxSpeed, 0f),
                    Time.deltaTime);
                return;
            }

            if (wasThinking)
            {
                wasThinking = false;
                followVelocity = Vector3.zero;
            }

            bool isNudging = UpdateHandNudge();

            if (facingCamera == null)
            {
                facingCamera = Camera.main;
            }
            if (facingCamera != null && !isNudging)
            {
                UpdateFovFollow();
            }

            ApplyIdleFloatOffset(isNudging);
        }

        private void UpdateFovFollow()
        {
            Vector3 viewportPoint = facingCamera.WorldToViewportPoint(transform.position);
            bool insideStartMargin = IsInsideViewport(viewportPoint, FovFollowStartMargin);
            bool insideStopMargin = IsInsideViewport(viewportPoint, FovFollowStopMargin);

            if (isSettlingFov)
            {
                if (!insideStartMargin)
                {
                    isSettlingFov = false;
                    isChasingFov = true;
                }
                else
                {
                    MoveTowardFollowTarget();
                    if (HasSettledAtFollowTarget())
                    {
                        isSettlingFov = false;
                        followVelocity = Vector3.zero;
                    }
                    return;
                }
            }

            if (!isChasingFov)
            {
                if (insideStartMargin)
                {
                    return;
                }

                isChasingFov = true;
            }

            if (insideStopMargin)
            {
                isChasingFov = false;
                isSettlingFov = true;
                followTargetPosition = transform.position;
            }
            else
            {
                followTargetPosition = GetDesiredFollowPosition();
            }

            MoveTowardFollowTarget();
            if (isSettlingFov && HasSettledAtFollowTarget())
            {
                isSettlingFov = false;
                followVelocity = Vector3.zero;
            }
        }

        public void OnLocateSpace(Pose surfacePose, bool success)
        {
            bool hasSurface = success;
            if (TryLocateSpace(out Pose surfaceAboveOrb))
            {
                surfacePose = surfaceAboveOrb;
                hasSurface = true;
            }

            hasUserGrabbed = true;
            isFollowingUser = false;
            Vector3 placementPosition = transform.position;
            List<TableSample> samples = ScanTableSurface(placementPosition);
            if (TryEstimateTableSurface(samples, placementPosition, out Pose tableSurface, out _, out _))
            {
                surfacePose = tableSurface;
                hasSurface = true;
            }

            if (!hasSurface)
            {
                placeWithAnchor.OnLocateSpace(surfacePose, false);
                return;
            }

            float minimumHeight = GetOrbExtentAlong(surfacePose.up)
                + Mathf.Max(0f, tableSurfaceClearance);
            float currentHeight = Vector3.Dot(
                placementPosition - surfacePose.position,
                surfacePose.up);
            if (currentHeight < minimumHeight)
            {
                placementPosition += surfacePose.up * (minimumHeight - currentHeight);
            }

            BeginPlacement(surfacePose, placementPosition);
        }

        private List<TableSample> ScanTableSurface(Vector3 placementPosition)
        {
            List<TableSample> samples = new(TableScanColumns * TableScanRows);
            if (environmentRaycastManager == null)
            {
                environmentRaycastManager = FindAnyObjectByType<EnvironmentRaycastManager>();
            }

            if (environmentRaycastManager == null)
            {
                return samples;
            }

            Ray centerRay = GetRaycastRay();
            for (int row = 0; row < TableScanRows; row++)
            {
                float offsetZ = Mathf.Lerp(
                    -TableScanHalfExtent,
                    TableScanHalfExtent,
                    row / (float)(TableScanRows - 1));
                for (int column = 0; column < TableScanColumns; column++)
                {
                    float offsetX = Mathf.Lerp(
                        -TableScanHalfExtent,
                        TableScanHalfExtent,
                        column / (float)(TableScanColumns - 1));
                    Ray ray = new Ray(
                        centerRay.origin + Vector3.right * offsetX + Vector3.forward * offsetZ,
                        centerRay.direction);
                    if (environmentRaycastManager.Raycast(ray, out EnvironmentRaycastHit hit, 5f)
                        && hit.normalConfidence > 0.4f
                        && Vector3.Dot(hit.normal.normalized, Vector3.up) > 0.7f)
                    {
                        samples.Add(new TableSample(hit.point, hit.normal.normalized));
                    }
                }
            }

            return samples;
        }

        private bool TryEstimateTableSurface(
            List<TableSample> samples,
            Vector3 placementPosition,
            out Pose tableSurface,
            out Vector2 footprintMin,
            out Vector2 footprintMax)
        {
            tableSurface = default;
            footprintMin = default;
            footprintMax = default;
            int bestCount = 0;
            float bestHeightDistance = float.PositiveInfinity;
            bool bestIsAbove = false;
            Vector2 target = new(placementPosition.x, placementPosition.z);

            foreach (TableSample seed in samples)
            {
                Vector3 normalSum = Vector3.zero;
                Vector3 pointSum = Vector3.zero;
                Vector2 min = new(float.PositiveInfinity, float.PositiveInfinity);
                Vector2 max = new(float.NegativeInfinity, float.NegativeInfinity);
                int count = 0;

                foreach (TableSample sample in samples)
                {
                    if (Vector3.Dot(seed.normal, sample.normal) < 0.9f
                        || Mathf.Abs(seed.point.y - sample.point.y) > TablePlaneTolerance)
                    {
                        continue;
                    }

                    pointSum += sample.point;
                    normalSum += sample.normal;
                    min = Vector2.Min(min, new Vector2(sample.point.x, sample.point.z));
                    max = Vector2.Max(max, new Vector2(sample.point.x, sample.point.z));
                    count++;
                }

                if (count < TableMinimumSamples
                    || !IsInsideBounds(target, min, max, TableFootprintPadding))
                {
                    continue;
                }

                Vector3 center = pointSum / count;
                float heightDistance = Mathf.Abs(center.y - placementPosition.y);
                if (heightDistance > 1.2f)
                {
                    continue;
                }

                bool isAbove = center.y >= placementPosition.y - 0.03f;
                bool isBetter = bestCount == 0
                    || (isAbove && !bestIsAbove)
                    || (isAbove == bestIsAbove
                        && (heightDistance < bestHeightDistance - 0.03f
                            || (Mathf.Abs(heightDistance - bestHeightDistance) <= 0.03f
                                && count > bestCount)));
                if (!isBetter)
                {
                    continue;
                }

                bestCount = count;
                bestHeightDistance = heightDistance;
                bestIsAbove = isAbove;
                footprintMin = min;
                footprintMax = max;
                Vector3 normal = normalSum.normalized;
                Vector3 forward = Vector3.ProjectOnPlane(Vector3.forward, normal).normalized;
                if (forward.sqrMagnitude < 0.0001f)
                {
                    forward = Vector3.ProjectOnPlane(Vector3.right, normal).normalized;
                }

                tableSurface = new Pose(center, Quaternion.LookRotation(forward, normal));
            }

            return bestCount > 0;
        }

        private static bool IsInsideBounds(Vector2 point, Vector2 min, Vector2 max, float padding)
        {
            return point.x >= min.x - padding
                && point.x <= max.x + padding
                && point.y >= min.y - padding
                && point.y <= max.y + padding;
        }

        private readonly struct TableSample
        {
            public readonly Vector3 point;
            public readonly Vector3 normal;

            public TableSample(Vector3 point, Vector3 normal)
            {
                this.point = point;
                this.normal = normal;
            }
        }

        private void BeginPlacement(Pose surfacePose, Vector3 targetPosition)
        {
            surfacePointInReference = surfacePose.position;
            surfaceNormalInReference = surfacePose.up;
            hasLocatedSurface = true;
            surfaceReferenceTransform = null;
            hasSurfaceReference = false;
            isFollowingUser = false;
            isChasingFov = false;
            isSettlingFov = false;
            wasThinking = false;
            followVelocity = Vector3.zero;
            appliedFloatOffset = Vector3.zero;
            floatBlend = 0f;
            ResetNudgeState();

            startPosition = transform.position;
            if (facingCamera == null)
            {
                facingCamera = Camera.main;
            }
            Quaternion facingRotation = transform.rotation;
            if (facingCamera != null)
            {
                Vector3 toUser = Vector3.ProjectOnPlane(
                    facingCamera.transform.position - targetPosition,
                    Vector3.up);
                if (toUser.sqrMagnitude > 0.0001f)
                {
                    facingRotation = Quaternion.LookRotation(toUser, Vector3.up);
                }
            }
            targetPose = new Pose(targetPosition, facingRotation);
            currentRestPosition = targetPosition;
            transitionElapsed = 0f;
            isTransitioning = true;
        }

        private void Update()
        {
            if (grabbable.SelectingPointsCount > 0)
            {
                hasUserGrabbed = true;
                if (isTransitioning)
                {
                    isTransitioning = false;
                }
                return;
            }

            if (!isTransitioning)
            {
                return;
            }

            transitionElapsed += Time.deltaTime;
            float progress = Mathf.Clamp01(
                transitionElapsed / Mathf.Max(transitionDuration, 0.01f));
            float easedProgress = Mathf.SmoothStep(0f, 1f, progress);
            transform.position = Vector3.Lerp(
                startPosition,
                targetPose.position,
                easedProgress);

            if (progress < 1f)
            {
                return;
            }

            isTransitioning = false;
            placeWithAnchor.RequestMove(targetPose);
            currentRestPosition = targetPose.position;
            isFollowingUser = true;
            skipNextFollowFrame = true;
        }

        private void CacheSurfaceReference()
        {
            if (hasSurfaceReference)
            {
                return;
            }

            surfaceReferenceTransform = transform.parent;
            if (surfaceReferenceTransform != null)
            {
                surfacePointInReference =
                    surfaceReferenceTransform.InverseTransformPoint(surfacePointInReference);
                surfaceNormalInReference =
                    surfaceReferenceTransform.InverseTransformDirection(surfaceNormalInReference).normalized;
            }

            hasSurfaceReference = true;
        }

        private void ApplyIdleFloatOffset(bool isNudging = false)
        {
            if (isNudging)
            {
                floatBlend = Mathf.MoveTowards(floatBlend, 0f, Time.deltaTime * 4f);
            }
            else
            {
                floatBlend = Mathf.MoveTowards(floatBlend, 1f, Time.deltaTime);
            }

            if (floatBlend <= 0.0001f)
            {
                appliedFloatOffset = Vector3.zero;
                return;
            }

            float phase = Time.time * (2f * Mathf.PI / Mathf.Max(idleFloatPeriod, 0.1f));
            float radius = Mathf.Max(idleFloatRadius, 0f) * floatBlend;
            Vector3 surfaceNormal = surfaceReferenceTransform != null
                ? surfaceReferenceTransform.TransformDirection(surfaceNormalInReference).normalized
                : surfaceNormalInReference.normalized;
            Vector3 surfaceRight = surfaceReferenceTransform != null
                ? surfaceReferenceTransform.right
                : targetPose.right;
            Vector3 surfaceForward = surfaceReferenceTransform != null
                ? surfaceReferenceTransform.forward
                : targetPose.forward;

            appliedFloatOffset =
                surfaceNormal * (Mathf.Sin(phase) * radius * 0.55f)
                + surfaceRight * (Mathf.Sin(phase * 0.73f + 1.7f) * radius * 0.45f)
                + surfaceForward * (Mathf.Sin(phase * 0.53f + 3.1f) * radius * 0.35f);
            transform.position += appliedFloatOffset;
        }

        private void EnsureHandReferences()
        {
            if (handSkeletons == null || handSkeletons.Length == 0)
            {
                handSkeletons = FindObjectsByType<OVRSkeleton>(FindObjectsSortMode.None);
            }
            if (ovrHands == null || ovrHands.Length == 0)
            {
                ovrHands = FindObjectsByType<OVRHand>(FindObjectsSortMode.None);
            }
            if (cameraRig == null)
            {
                cameraRig = FindAnyObjectByType<OVRCameraRig>();
            }
        }

        private struct HandContactPoint
        {
            public Vector3 position;
            public Vector3 velocity;
            public float radius;
        }

        private List<HandContactPoint> GatherHandContactPoints()
        {
            List<HandContactPoint> points = new(48);

            if (handSkeletons != null)
            {
                for (int s = 0; s < handSkeletons.Length; s++)
                {
                    OVRSkeleton skeleton = handSkeletons[s];
                    if (skeleton == null || !IsHandSkeleton(skeleton) || !skeleton.IsDataValid)
                    {
                        continue;
                    }

                    IList<OVRBone> bones = skeleton.Bones;
                    if (bones == null || bones.Count == 0)
                    {
                        continue;
                    }

                    for (int b = 0; b < bones.Count; b++)
                    {
                        OVRBone bone = bones[b];
                        if (bone == null || bone.Transform == null)
                        {
                            continue;
                        }

                        Vector3 pos = bone.Transform.position;
                        Vector3 vel = GetBoneVelocity(bone.Transform, pos);
                        float radius = IsFingertip(bone.Id) ? 0.008f : 0.012f;
                        points.Add(new HandContactPoint
                        {
                            position = pos,
                            velocity = vel,
                            radius = radius
                        });
                    }
                }
            }

            if (points.Count == 0 && ovrHands != null)
            {
                for (int h = 0; h < ovrHands.Length; h++)
                {
                    OVRHand hand = ovrHands[h];
                    if (hand == null || !hand.IsTracked)
                    {
                        continue;
                    }

                    Vector3 wristPos = hand.transform.position;
                    Vector3 wristVel = GetBoneVelocity(hand.transform, wristPos);
                    points.Add(new HandContactPoint
                    {
                        position = wristPos,
                        velocity = wristVel,
                        radius = 0.02f
                    });

                    if (hand.PointerPose != null)
                    {
                        Vector3 ptrPos = hand.PointerPose.position;
                        Vector3 ptrVel = GetBoneVelocity(hand.PointerPose, ptrPos);
                        points.Add(new HandContactPoint
                        {
                            position = ptrPos,
                            velocity = ptrVel,
                            radius = 0.01f
                        });
                    }
                }
            }

            if (points.Count == 0 && cameraRig != null)
            {
                if (cameraRig.leftHandAnchor != null)
                {
                    Vector3 pos = cameraRig.leftHandAnchor.position;
                    Vector3 vel = GetBoneVelocity(cameraRig.leftHandAnchor, pos);
                    points.Add(new HandContactPoint
                    {
                        position = pos,
                        velocity = vel,
                        radius = 0.02f
                    });
                }
                if (cameraRig.rightHandAnchor != null)
                {
                    Vector3 pos = cameraRig.rightHandAnchor.position;
                    Vector3 vel = GetBoneVelocity(cameraRig.rightHandAnchor, pos);
                    points.Add(new HandContactPoint
                    {
                        position = pos,
                        velocity = vel,
                        radius = 0.02f
                    });
                }
            }

            return points;
        }

        private Vector3 GetBoneVelocity(Transform t, Vector3 currentPos)
        {
            Vector3 vel = Vector3.zero;
            if (previousBonePositions.TryGetValue(t, out Vector3 prevPos))
            {
                float dt = Time.deltaTime;
                if (dt > 0.0001f)
                {
                    Vector3 delta = currentPos - prevPos;
                    if (delta.sqrMagnitude < 0.25f)
                    {
                        vel = delta / dt;
                        if (vel.sqrMagnitude > 25f)
                        {
                            vel = vel.normalized * 5f;
                        }
                    }
                }
            }
            previousBonePositions[t] = currentPos;

            Vector3 smoothedVel = smoothedBoneVelocities.TryGetValue(t, out Vector3 prevSmoothed)
                ? prevSmoothed
                : Vector3.zero;
            float blend = 1f - Mathf.Exp(-Time.deltaTime / HandVelocitySmoothTime);
            smoothedVel = Vector3.Lerp(smoothedVel, vel, blend);
            smoothedBoneVelocities[t] = smoothedVel;
            return smoothedVel;
        }

        private static bool IsHandSkeleton(OVRSkeleton skeleton)
        {
            if (skeleton == null)
            {
                return false;
            }

            OVRSkeleton.SkeletonType type = skeleton.GetSkeletonType();
            return type == OVRSkeleton.SkeletonType.HandLeft
                || type == OVRSkeleton.SkeletonType.HandRight
                || type == OVRSkeleton.SkeletonType.XRHandLeft
                || type == OVRSkeleton.SkeletonType.XRHandRight;
        }

        private static bool IsFingertip(OVRSkeleton.BoneId boneId)
        {
            return boneId == OVRSkeleton.BoneId.Hand_ThumbTip
                || boneId == OVRSkeleton.BoneId.Hand_IndexTip
                || boneId == OVRSkeleton.BoneId.Hand_MiddleTip
                || boneId == OVRSkeleton.BoneId.Hand_RingTip
                || boneId == OVRSkeleton.BoneId.Hand_PinkyTip
                || boneId == OVRSkeleton.BoneId.XRHand_ThumbTip
                || boneId == OVRSkeleton.BoneId.XRHand_IndexTip
                || boneId == OVRSkeleton.BoneId.XRHand_MiddleTip
                || boneId == OVRSkeleton.BoneId.XRHand_RingTip
                || boneId == OVRSkeleton.BoneId.XRHand_LittleTip;
        }

        private bool UpdateHandNudge()
        {
            if (!hasLocatedSurface || !isFollowingUser || isTransitioning || grabbable.SelectingPointsCount > 0)
            {
                ResetNudgeState();
                return false;
            }

            EnsureHandReferences();

            List<HandContactPoint> contactPoints = GatherHandContactPoints();
            if (isPunchActive)
            {
                StepPunch();
                return true;
            }

            Vector3 orbCenter = transform.position;
            float orbRadius = Mathf.Max(0.03f, handNudgeRadius);

            Vector3 totalPushDir = Vector3.zero;
            Vector3 deepestPushDir = Vector3.zero;
            float maxPenetration = 0f;
            float maxPushVelocity = 0f;
            int contactCount = 0;

            for (int i = 0; i < contactPoints.Count; i++)
            {
                HandContactPoint pt = contactPoints[i];
                Vector3 toOrb = orbCenter - pt.position;
                float dist = toOrb.magnitude;
                float combinedRadius = orbRadius + pt.radius;

                if (dist < combinedRadius)
                {
                    float penetration = combinedRadius - dist;
                    Vector3 pushDir = dist > 0.0005f ? toOrb / dist : -transform.forward;

                    contactCount++;
                    totalPushDir += pushDir * penetration;

                    if (penetration > maxPenetration)
                    {
                        maxPenetration = penetration;
                        deepestPushDir = pushDir;
                    }

                    float velAlongPush = Vector3.Dot(pt.velocity, pushDir);
                    if (velAlongPush > maxPushVelocity)
                    {
                        maxPushVelocity = velAlongPush;
                    }
                }
            }

            if (contactCount == 0)
            {
                launchArmed = true;
                return false;
            }

            Vector3 finalPushDir = totalPushDir.sqrMagnitude > 0.0001f
                ? totalPushDir.normalized
                : deepestPushDir;

            if (launchArmed && maxPushVelocity > 0.01f && maxPushVelocity >= punchSpeedThreshold)
            {
                float launchDistance = Mathf.Clamp(
                    (maxPushVelocity - punchSpeedThreshold) * punchDistancePerSpeed,
                    0f,
                    punchMaxDistance);
                StartPunch(finalPushDir, launchDistance);
                StepPunch();
                return true;
            }

            Vector3 before = transform.position;
            Vector3 after = ClampAboveSurface(before + finalPushDir * Mathf.Min(maxPenetration, 0.025f));
            transform.position = after;
            currentRestPosition += after - before;
            followVelocity = Vector3.zero;
            isChasingFov = false;
            isSettlingFov = false;

            return true;
        }

        private void StartPunch(Vector3 pushDir, float launchDistance)
        {
            punchOrigin = transform.position;
            punchTarget = ClampAboveSurface(punchOrigin + pushDir * launchDistance);
            punchReturns = IsBeyondArmLength(punchTarget);
            punchOutTime = Mathf.Max(
                punchOutDuration,
                Vector3.Distance(punchOrigin, punchTarget) / Mathf.Max(0.01f, punchTravelSpeed));
            currentRestPosition = punchReturns ? punchOrigin : punchTarget;
            followVelocity = Vector3.zero;
            isChasingFov = false;
            isSettlingFov = false;
            isPunchActive = true;
            launchArmed = false;
            punchElapsed = 0f;
        }

        private void StepPunch()
        {
            punchElapsed += Time.deltaTime;

            if (punchElapsed < punchOutTime)
            {
                float linearT = punchElapsed / punchOutTime;
                float outT = 1f - (1f - linearT) * (1f - linearT);
                transform.position = Vector3.Lerp(punchOrigin, punchTarget, outT);
                return;
            }

            if (!punchReturns)
            {
                transform.position = punchTarget;
                isPunchActive = false;
                return;
            }

            float returnT = Mathf.Clamp01((punchElapsed - punchOutTime) / Mathf.Max(0.01f, transitionDuration));
            transform.position = Vector3.Lerp(punchTarget, punchOrigin, Mathf.SmoothStep(0f, 1f, returnT));
            if (returnT >= 1f)
            {
                isPunchActive = false;
            }
        }

        private bool IsBeyondArmLength(Vector3 position)
        {
            if (cameraRig == null)
            {
                return true;
            }

            return Vector3.Distance(cameraRig.centerEyeAnchor.position, position) > punchArmLength;
        }

        private void GetSurfaceFrame(out Vector3 point, out Vector3 normal)
        {
            if (surfaceReferenceTransform != null)
            {
                point = surfaceReferenceTransform.TransformPoint(surfacePointInReference);
                normal = surfaceReferenceTransform.TransformDirection(surfaceNormalInReference).normalized;
            }
            else
            {
                point = surfacePointInReference;
                normal = surfaceNormalInReference.normalized;
            }
        }

        private Vector3 ClampAboveSurface(Vector3 position)
        {
            GetSurfaceFrame(out Vector3 surfacePoint, out Vector3 surfaceNormal);
            float minHeight = GetOrbExtentAlong(surfaceNormal) + Mathf.Max(0f, tableSurfaceClearance);
            float height = Vector3.Dot(position - surfacePoint, surfaceNormal);
            return height < minHeight
                ? position + surfaceNormal * (minHeight - height)
                : position;
        }

        private void ResetNudgeState()
        {
            isPunchActive = false;
            punchElapsed = 0f;
            // Stale bone history would turn a gap in hand tracking into a velocity spike on resume.
            previousBonePositions.Clear();
            smoothedBoneVelocities.Clear();
        }

        private Vector3 GetDesiredFollowPosition()
        {
            Vector3 surfacePoint = surfaceReferenceTransform != null
                ? surfaceReferenceTransform.TransformPoint(surfacePointInReference)
                : surfacePointInReference;
            Vector3 surfaceNormal = surfaceReferenceTransform != null
                ? surfaceReferenceTransform.TransformDirection(surfaceNormalInReference).normalized
                : surfaceNormalInReference.normalized;

            Transform cameraTransform = facingCamera.transform;
            Vector3 cameraOnPlane = cameraTransform.position
                - surfaceNormal * Vector3.Dot(cameraTransform.position - surfacePoint, surfaceNormal);
            Vector3 forwardOnPlane = Vector3.ProjectOnPlane(cameraTransform.forward, surfaceNormal);
            if (forwardOnPlane.sqrMagnitude < 0.0001f)
            {
                forwardOnPlane = Vector3.ProjectOnPlane(transform.forward, surfaceNormal);
            }
            forwardOnPlane.Normalize();

            Vector3 rightOnPlane = Vector3.ProjectOnPlane(cameraTransform.right, surfaceNormal);
            if (rightOnPlane.sqrMagnitude < 0.0001f)
            {
                rightOnPlane = Vector3.Cross(surfaceNormal, forwardOnPlane);
            }
            rightOnPlane.Normalize();

            Vector3 desiredSurfacePoint = cameraOnPlane
                + forwardOnPlane * followLookAheadDistance
                + rightOnPlane * followSideOffset;
            Vector3 centerPosition = GetAnchorCenterPosition();
            Vector3 centerOnPlane = centerPosition
                - surfaceNormal * Vector3.Dot(centerPosition - surfacePoint, surfaceNormal);
            Vector3 followOffset = Vector3.ProjectOnPlane(
                desiredSurfacePoint - centerOnPlane,
                surfaceNormal);
            float followLimit = Mathf.Max(0f, maxFollowDistance);
            if (followOffset.sqrMagnitude > followLimit * followLimit)
            {
                followOffset = followOffset.normalized * followLimit;
            }

            return centerPosition + followOffset;
        }

        private Vector3 GetAnchorCenterPosition()
        {
            if (currentRestPosition != Vector3.zero)
            {
                return currentRestPosition;
            }

            return surfaceReferenceTransform != null
                ? surfaceReferenceTransform.position
                : targetPose.position;
        }

        private float GetOrbExtentAlong(Vector3 surfaceNormal)
        {
            Vector3 absoluteNormal = new Vector3(
                Mathf.Abs(surfaceNormal.x),
                Mathf.Abs(surfaceNormal.y),
                Mathf.Abs(surfaceNormal.z));
            float extent = 0f;
            foreach (Renderer renderer in GetComponentsInChildren<Renderer>(true))
            {
                Bounds bounds = renderer.bounds;
                float projectedExtent = Vector3.Dot(absoluteNormal, bounds.extents)
                    + Mathf.Abs(Vector3.Dot(bounds.center - transform.position, surfaceNormal));
                extent = Mathf.Max(extent, projectedExtent);
            }

            return extent;
        }

        private static bool IsInsideViewport(Vector3 viewportPoint, float margin)
        {
            return viewportPoint.z > 0f
                && viewportPoint.x >= margin
                && viewportPoint.x <= 1f - margin
                && viewportPoint.y >= margin
                && viewportPoint.y <= 1f - margin;
        }

        private void MoveTowardFollowTarget()
        {
            transform.position = Vector3.SmoothDamp(
                transform.position,
                followTargetPosition,
                ref followVelocity,
                Mathf.Max(followSmoothTime, 0.01f),
                followMaxSpeed,
                Time.deltaTime);
        }

        private bool HasSettledAtFollowTarget()
        {
            return (transform.position - followTargetPosition).sqrMagnitude < 0.0001f
                && followVelocity.sqrMagnitude < 0.0001f;
        }
    }
}