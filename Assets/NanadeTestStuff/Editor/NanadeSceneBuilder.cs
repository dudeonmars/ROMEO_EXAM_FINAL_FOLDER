using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace NanadeTestStuff.Editor
{
    public static class NanadeSceneBuilder
    {
        private const string Root = "Assets/NanadeTestStuff";
        private const string ScenePath = Root + "/NanadeLiveOrbScene.unity";

        [MenuItem("Nanade/Create Live Orb Scene")]
        public static void CreateScene()
        {
            Directory.CreateDirectory(Root);

            Scene scene = EditorSceneManager.NewScene(
                NewSceneSetup.EmptyScene,
                NewSceneMode.Single);
            scene.name = "NanadeLiveOrbScene";

            CreateEnvironment();
            GameObject voice = CreateVoice();
            GameObject orb = CreateOrb(voice);
            CreateCameraAndLight();

            Selection.activeGameObject = orb;
            EditorSceneManager.SaveScene(scene, ScenePath);
            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();
            Debug.Log("[Nanade] Created " + ScenePath);
        }

        private static void CreateEnvironment()
        {
            Camera[] cameras = Object.FindObjectsByType<Camera>(FindObjectsSortMode.None);
            foreach (Camera camera in cameras)
            {
                Object.DestroyImmediate(camera.gameObject);
            }

            RenderSettings.ambientMode = AmbientMode.Trilight;
            RenderSettings.ambientSkyColor = new Color(0.10f, 0.14f, 0.22f);
            RenderSettings.ambientEquatorColor = new Color(0.05f, 0.07f, 0.11f);
            RenderSettings.ambientGroundColor = new Color(0.02f, 0.025f, 0.04f);
            RenderSettings.fog = false;
        }

        private static GameObject CreateVoice()
        {
            GameObject voice = new GameObject("Nanade Live Voice");
            voice.AddComponent<AudioSource>();
            QuestLiveVoice questVoice = voice.AddComponent<QuestLiveVoice>();
            questVoice.relayUrl = "ws://127.0.0.1:8080";
            questVoice.editorRelayUrl = "ws://127.0.0.1:8080";
            questVoice.outputLatencyAdjustmentSeconds = 0f;
            questVoice.diagnosticsEnabled = false;
            return voice;
        }

        private static GameObject CreateOrb(GameObject voice)
        {
            GameObject root = new GameObject("Nanade Live Orb");
            root.transform.position = new Vector3(0f, 0.15f, 2f);

            NanadeOrbController controller = root.AddComponent<NanadeOrbController>();
            controller.listeningDuration = 0.25f;
            controller.speakingDuration = 0.25f;
            controller.idleDuration = 0.25f;
            controller.idleSpinDuration = 0.8f;
            controller.idleSpinMinTurns = 0.2f;
            controller.idleSpinMaxTurns = 0.4f;
            controller.thinkingDuration = 8f;
            controller.thinkingBounceCyclesPerSecond = 1f;
            controller.thinkingDropletCycle = 1f;
            controller.thinkingDropletStretch = 0.256f;
            controller.thinkingDropletImpact = 0.1f;
            controller.thinkingRingScale = 0f;
            controller.rippleDuration = 0.5f;
            controller.wordStartPlaybackDelaySeconds = 0.35f;
            controller.rippleRadialDistance = 0.3f;
            controller.rippleScaleBoost = 0.05f;
            controller.rippleCenterBoost = 0.04f;
            controller.voice = voice.GetComponent<QuestLiveVoice>();
            controller.listeningThreshold = 0.018f;
            controller.silenceBeforeThinkingSeconds = 1f;
            controller.listeningEnterSeconds = 0f;
            controller.listeningExitSeconds = 0.05f;
            controller.speakingEnterSeconds = 0.08f;
            controller.speakingExitSeconds = 0.4f;
            controller.thinkingEnterSeconds = 0.18f;
            controller.thinkingExitSeconds = 0.25f;

            Material coreMaterial = CreateMaterial(
                "Nanade Core Glass",
                new Color(0.14f, 0.44f, 0.96f, 0.72f),
                metallic: 0.15f,
                smoothness: 0.92f,
                transparent: false,
                emission: 1.2f);
            Material ringMaterial = CreateMaterial(
                "Nanade Ring",
                new Color(0.56f, 0.76f, 1f, 0.92f),
                metallic: 0.35f,
                smoothness: 0.88f,
                transparent: false,
                emission: 1.05f);
            Material earMaterial = CreateMaterial(
                "Nanade Ear",
                new Color(0.35f, 0.84f, 1f, 0.7f),
                metallic: 0.1f,
                smoothness: 0.95f,
                transparent: true,
                emission: 1.6f);

            GameObject core = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            core.name = "Luminous Core";
            core.transform.SetParent(root.transform, false);
            core.transform.localPosition = Vector3.zero;
            core.transform.localScale = Vector3.one * 0.34f;
            core.GetComponent<Renderer>().sharedMaterial = coreMaterial;
            NanadeOrbCore coreAnimation = core.AddComponent<NanadeOrbCore>();
            coreAnimation.breathCyclesPerSecond = 1.1f;

            GameObject halo = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            halo.name = "Soft Aura";
            halo.transform.SetParent(root.transform, false);
            halo.transform.localPosition = Vector3.zero;
            halo.transform.localScale = Vector3.one * 0.54f;
            halo.GetComponent<Renderer>().sharedMaterial = CreateMaterial(
                "Nanade Aura",
                new Color(0.22f, 0.58f, 1f, 0.12f),
                metallic: 0f,
                smoothness: 0.6f,
                transparent: true,
                emission: 0.65f);

            SphereCollider coreCollider = core.GetComponent<SphereCollider>();
            Object.DestroyImmediate(coreCollider);
            Object.DestroyImmediate(halo.GetComponent<SphereCollider>());

            Transform earLeft = CreateEar(root.transform, earMaterial, 0, new Vector3(-0.46f, 0.02f, 0.02f));
            Transform earRight = CreateEar(root.transform, earMaterial, 1, new Vector3(0.46f, 0.02f, 0.02f));

            Mesh torusMesh = CreateTorusAsset();
            Vector3[] ringPositions =
            {
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0f),
                new Vector3(0f, 0f, 0f)
            };
            Vector3[] ringRotations =
            {
                new Vector3(72f, 0f, 0f),
                new Vector3(18f, 62f, 18f),
                new Vector3(58f, 18f, 72f),
                new Vector3(-20f, 74f, -28f)
            };
            Vector3[] ringAxes =
            {
                new Vector3(0.18f, 1f, 0.12f),
                new Vector3(0.9f, 0.25f, 0.1f),
                new Vector3(0.2f, 0.75f, 0.65f),
                new Vector3(0.8f, 0.3f, 0.55f)
            };

            for (int i = 0; i < ringPositions.Length; i++)
            {
                GameObject ring = new GameObject("Glass Ring " + (i + 1));
                ring.transform.SetParent(root.transform, false);
                ring.transform.localPosition = ringPositions[i];
                ring.transform.localEulerAngles = ringRotations[i];
                ring.transform.localScale = Vector3.one * (0.78f + i * 0.055f);

                MeshFilter filter = ring.AddComponent<MeshFilter>();
                filter.sharedMesh = torusMesh;
                MeshRenderer renderer = ring.AddComponent<MeshRenderer>();
                renderer.sharedMaterial = ringMaterial;

                NanadeOrbRing ringAnimation = ring.AddComponent<NanadeOrbRing>();
                ringAnimation.ringIndex = i;
                ringAnimation.earIndex = i % 2;
                ringAnimation.listeningTarget = i % 2 == 0 ? earLeft : earRight;
                ringAnimation.rotationAxis = ringAxes[i];
                ringAnimation.direction = i % 2 == 0 ? 1f : -1f;
                ringAnimation.degreesPerSecond = 9f + i * 1.4f;
                ringAnimation.wobble = 0.08f;
            }

            return root;
        }

        private static Transform CreateEar(
            Transform parent,
            Material material,
            int earIndex,
            Vector3 position)
        {
            GameObject ear = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            ear.name = earIndex == 0 ? "Listening Lens Left" : "Listening Lens Right";
            ear.transform.SetParent(parent, false);
            ear.transform.localPosition = position;
            ear.transform.localScale = Vector3.zero;
            ear.GetComponent<Renderer>().sharedMaterial = material;
            Object.DestroyImmediate(ear.GetComponent<SphereCollider>());

            NanadeOrbEar earAnimation = ear.AddComponent<NanadeOrbEar>();
            earAnimation.earIndex = earIndex;
            earAnimation.overshoot = 0.18f;
            ear.transform.localScale = Vector3.one * 0.17f;
            return ear.transform;
        }

        private static void CreateCameraAndLight()
        {
            GameObject cameraObject = new GameObject("Nanade Camera");
            Camera camera = cameraObject.AddComponent<Camera>();
            cameraObject.tag = "MainCamera";
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = new Color(0.018f, 0.025f, 0.043f, 1f);
            camera.fieldOfView = 58f;
            camera.nearClipPlane = 0.01f;
            camera.farClipPlane = 100f;
            cameraObject.transform.position = new Vector3(0f, 0.15f, -3.2f);
            cameraObject.transform.LookAt(new Vector3(0f, 0.15f, 2f));

            AudioListener listener = cameraObject.AddComponent<AudioListener>();
            listener.enabled = true;

            GameObject lightObject = new GameObject("Nanade Key Light");
            Light light = lightObject.AddComponent<Light>();
            light.type = LightType.Directional;
            light.color = new Color(0.75f, 0.86f, 1f);
            light.intensity = 1.15f;
            lightObject.transform.rotation = Quaternion.Euler(38f, -24f, 0f);

            GameObject rimObject = new GameObject("Nanade Rim Light");
            Light rim = rimObject.AddComponent<Light>();
            rim.type = LightType.Point;
            rim.color = new Color(0.22f, 0.62f, 1f);
            rim.intensity = 1.4f;
            rim.range = 8f;
            rimObject.transform.position = new Vector3(-2f, 1.4f, 1f);
        }

        private static Material CreateMaterial(
            string name,
            Color color,
            float metallic,
            float smoothness,
            bool transparent,
            float emission)
        {
            Shader shader = Shader.Find("Universal Render Pipeline/Lit");
            if (shader == null)
            {
                shader = Shader.Find("Standard");
            }

            Material material = new Material(shader)
            {
                name = name
            };
            material.color = color;

            if (material.HasProperty("_BaseColor"))
            {
                material.SetColor("_BaseColor", color);
            }
            if (material.HasProperty("_Metallic"))
            {
                material.SetFloat("_Metallic", metallic);
            }
            if (material.HasProperty("_Smoothness"))
            {
                material.SetFloat("_Smoothness", smoothness);
            }
            if (material.HasProperty("_EmissionColor"))
            {
                material.EnableKeyword("_EMISSION");
                material.SetColor("_EmissionColor", color * emission);
            }

            if (transparent)
            {
                material.SetOverrideTag("RenderType", "Transparent");
                material.SetFloat("_Surface", 1f);
                material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
                material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
                material.SetInt("_ZWrite", 0);
                material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                material.renderQueue = (int)RenderQueue.Transparent;
            }

            AssetDatabase.CreateAsset(material, Root + "/" + name.Replace(" ", "") + ".mat");
            return material;
        }

        private static Mesh CreateTorusAsset()
        {
            string meshPath = Root + "/NanadeGlassTorus.mesh";
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(meshPath);
            if (existing != null)
            {
                return existing;
            }

            const int radialSegments = 48;
            const int tubularSegments = 12;
            const float majorRadius = 0.58f;
            const float minorRadius = 0.035f;

            Vector3[] vertices = new Vector3[(radialSegments + 1) * (tubularSegments + 1)];
            Vector3[] normals = new Vector3[vertices.Length];
            Vector2[] uv = new Vector2[vertices.Length];
            int[] triangles = new int[radialSegments * tubularSegments * 6];

            int vertex = 0;
            for (int i = 0; i <= radialSegments; i++)
            {
                float u = i / (float)radialSegments * Mathf.PI * 2f;
                for (int j = 0; j <= tubularSegments; j++)
                {
                    float v = j / (float)tubularSegments * Mathf.PI * 2f;
                    Vector3 normal = new Vector3(
                        Mathf.Cos(u) * Mathf.Cos(v),
                        Mathf.Sin(u) * Mathf.Cos(v),
                        Mathf.Sin(v));
                    Vector3 position = new Vector3(
                        (majorRadius + minorRadius * Mathf.Cos(v)) * Mathf.Cos(u),
                        (majorRadius + minorRadius * Mathf.Cos(v)) * Mathf.Sin(u),
                        minorRadius * Mathf.Sin(v));
                    vertices[vertex] = position;
                    normals[vertex] = normal;
                    uv[vertex] = new Vector2(i / (float)radialSegments, j / (float)tubularSegments);
                    vertex++;
                }
            }

            int triangle = 0;
            for (int i = 0; i < radialSegments; i++)
            {
                for (int j = 0; j < tubularSegments; j++)
                {
                    int a = i * (tubularSegments + 1) + j;
                    int b = (i + 1) * (tubularSegments + 1) + j;
                    int c = (i + 1) * (tubularSegments + 1) + j + 1;
                    int d = i * (tubularSegments + 1) + j + 1;
                    triangles[triangle++] = a;
                    triangles[triangle++] = d;
                    triangles[triangle++] = b;
                    triangles[triangle++] = b;
                    triangles[triangle++] = d;
                    triangles[triangle++] = c;
                }
            }

            Mesh mesh = new Mesh
            {
                name = "Nanade Glass Torus",
                vertices = vertices,
                normals = normals,
                uv = uv,
                triangles = triangles
            };
            mesh.RecalculateBounds();

            AssetDatabase.CreateAsset(mesh, meshPath);
            return mesh;
        }
    }
}
