# Agent Romeo

Unity mixed-reality apartment-hunting evaluation for Meta Quest. Participants
use a live voice conversation to help a fictional client choose an apartment.
A local macOS relay connects the headset to GPT-Live while keeping the API key
off the device.

## Requirements

- macOS
- Unity `6000.3.9f1`
- Meta Quest headset with USB debugging enabled
- Node.js and npm
- An OpenAI API key with access to the configured GPT-Live model and Responses backend model

## First-time server setup

From the repository root:

```bash
cd server
npm install
cp .env.example .env
```

Open `server/.env` and add the API key:

```env
OPENAI_API_KEY=your_api_key_here
```

Never put the API key in Unity, the headset build, or source control.

## Start the relay on macOS

Open Terminal 1:

```bash
cd server
set -a
. ./.env
set +a
npm start
```

Leave this terminal running. Verify the relay from Terminal 2:

```bash
curl http://127.0.0.1:8080/health
```

The expected response is:

```json
{"ok":true}
```

## Run in Unity

Open the repository folder in Unity Hub and open
`Assets/NanadeTestStuff/ApartmentSelectionEvaluation.unity`. This is the first
scene in Build Settings and the scene that launches on Quest. On its `Nanade
Live Voice` object, use `ApartmentEvaluationSettings` to select Scenario A or B
and the VoiceOnly or Embodied condition. The evaluation begins when the
participant says `romeo start evaluation`.

When running in the Unity Editor or Meta XR Simulator, the application uses:

```text
ws://127.0.0.1:8080
```

The relay can be started before or after pressing Play. While the headset is
worn, the app keeps retrying the relay every 2 seconds by default
(`reconnectIntervalSeconds` on `QuestLiveVoice`). Removing the headset pauses
the session and stops the microphone. Putting it back on starts a fresh
GPT-Live session. The Editor and Meta XR Simulator ignore headset presence.

## Connect the Quest over USB

Connect the Quest by USB, put on the headset, and accept the USB debugging
prompt. Use Unity's bundled macOS ADB:

```bash
ADB="/Applications/Unity/Hub/Editor/6000.3.9f1/PlaybackEngines/AndroidPlayer/SDK/platform-tools/adb"
"$ADB" devices
```

The headset should appear as `device`. Create the port forwarding rule:

```bash
"$ADB" reverse tcp:8080 tcp:8080
"$ADB" reverse --list
```

The Quest build should use:

```text
ws://127.0.0.1:8080
```

Build and install the Android application from Unity, then launch it on the
Quest while the relay and ADB forwarding rule are active.

## Stop USB forwarding

Remove the forwarding rule when finished:

```bash
"$ADB" reverse --remove tcp:8080
```

Stop the relay with `Ctrl-C` in its terminal.

## Troubleshooting

- `unauthorized`: accept the USB debugging prompt inside the headset.
- No ADB device: reconnect the cable and run `"$ADB" devices` again.
- Relay error: confirm `server/.env` contains a valid key and that `npm start`
  is still running.
- Connection refused: confirm the relay is running and port `8080` is forwarded.
- Do not use `localhost` or `127.0.0.1` on a Quest build unless ADB reverse
  forwarding is active. Without USB forwarding, use the Mac's LAN IP instead.

For more relay details, see [`server/README.md`](server/README.md).
