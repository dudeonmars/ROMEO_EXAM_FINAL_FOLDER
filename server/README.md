# Agent Romeo GPT-Live relay

This relay keeps the OpenAI API key off the Quest headset. Unity connects to
the relay over the local network, and the relay connects to GPT-Live 1.

## Setup

From the repository root:

```bash
cd server
npm install
cp .env.example .env
```

Set `OPENAI_API_KEY` in `.env`, then start the relay:

```bash
set -a
. ./.env
set +a
npm start
```

The relay listens on `0.0.0.0:8080` by default. This is the bind address, not a
client URL: it allows both the laptop and the Quest to connect.

Use these client URLs:

- Unity Editor and Meta XR Simulator: `ws://127.0.0.1:8080`
- Quest over USB with ADB reverse: `ws://127.0.0.1:8080`
- Quest over Wi-Fi: use the laptop's current LAN IP, for example
  `ws://10.27.8.85:8080`

### Quest USB connection

Install Android Platform Tools so the `adb` command is available, connect the
Quest by USB, authorize USB debugging in the headset, and verify it:

```bash
adb devices
adb reverse tcp:8080 tcp:8080
adb reverse --list
```

With the USB reverse rule active, Quest `127.0.0.1:8080` is forwarded to the
laptop's local relay. Reconnect the rule after reconnecting the USB cable or
restarting the headset:

```bash
adb reverse --remove tcp:8080
```

Disconnect the Quest by removing the reverse rule, stopping the relay if it is
no longer needed, and then unplugging the USB cable. For wireless testing,
change the Quest `relayUrl` in the Unity scene back to the laptop's LAN address
before rebuilding.

Health check:

```bash
curl http://127.0.0.1:8080/health
```

The relay sends `session.start` to GPT-Live 1 and forwards the existing Unity
audio events without changing their format. The `/apartment-selection` route
configures a Responses backend with the apartment scenario tools; the `/`
route remains tool-free conversational voice chat. Set
`OPENAI_LIVE_BACKEND_MODEL` to a Responses model available to your API key.
Backend model and tool usage may incur separate charges.

The API key is read only from `OPENAI_API_KEY`; do not put it in Unity or
commit `.env`.

## Unity Editor and Meta XR Simulator

The scene uses `ws://127.0.0.1:8080` automatically when running in the Unity
Editor, so Meta XR Simulator can use the relay on the same computer. Android
builds use the configured computer LAN address instead.

The Meta XR Simulator application must be installed and activated through the
Meta XR menu in Unity before entering Play Mode. The simulator provides headset
and controller tracking; microphone input still comes from the computer's
selected Unity audio input device.

## Apartment-selection evaluation

Open `Assets/NanadeTestStuff/ApartmentSelectionEvaluation.unity`. On its
`Nanade Live Voice` object, use the `ApartmentEvaluationSettings` component to
select `ScenarioA` or `ScenarioB` and the `VoiceOnly` or `Embodied` condition.
Voice-only disables the orb renderers and their visual animation components;
the voice, microphone, relay, and passthrough remain active. The evaluation
scene also hides the interaction rig's rendered hand overlays while retaining
the rig.
The evaluation scene is first in Build Settings for Quest startup; the original
scene remains included after it.

The component adds the selected scenario and condition to the existing relay URL,
for example `/apartment-selection?scenario=a&condition=embodied`. Keep the URL's
host configured for the Editor or Quest as described above. Each new relay
connection starts with empty participant priorities and decision state. The AI
waits for the participant to say `romeo start evaluation`, then gives the same
task introduction and apartment-hunt invitation across scenarios and conditions. In
Embodied mode only, it also explains the orb's Idle, Listening, Thinking, and
Speaking states between the introduction and invitation. While each state is
named, the orb temporarily shows that state; after the explanation it returns
to its normal voice-driven behavior. During the task, sustained participant
speech takes priority over the Speaking visual; Thinking begins after 0.5
seconds of silence and times out to Idle after 5 seconds.
Microphone audio streams during the
opening; the prompt tells the AI to ignore interruptions and finish the script
before responding, but this is not a technical microphone mute.
Scenario tools are available immediately after the start tool succeeds; there
is no playback handshake or separate readiness gate. Normal GPT-Live
conversation continues, and the backend is used only when scenario facts or
task tools are needed, not as a required round trip for every utterance.
If the participant says no because they are not ready or asks for the introduction
again, the AI replays it.
Questions about the client or apartments get at most one or two specific facts;
the AI then names other available topics without giving their details. The
apartment tools return one section per call and have no whole-scenario section,
so only the requested facts enter the model's context.
A confirmed recommendation that meets all mandatory requirements is saved as a
JSON file under `server/data/decisions/`; start a new scene session for the next
participant.
The original `NanadeLiveOrbScene` continues to use the `/` route for
conversational voice chat.
