# AI voices

Bots talk over the normal team voice channel. You see the speaker icon and hear the call, without reading chat.

## How it works

1. The dialogue engine picks a line that fits the situation (`src/HumanBots/dialogue/*.json`).
2. The text goes to a speech server on your own computer ([Pocket TTS](https://github.com/kyutai-labs/pocket-tts), 127.0.0.1:8123, CPU only). No text leaves the computer.
3. HumanBots changes pitch and microphone sound, packs the audio as Opus and sends it as voice data of that bot. Known lines come from a small cache.

One bot per team talks at a time. The caller goes first, and a call that comes too late is dropped. A bot that dies in the middle of a sentence stops there. Dead bots can still give a short last info, like in chat.

## Setup

- Windows: `installer/install_sandbox.ps1` installs it (about 650 MB for the model). For an existing sandbox run `installer/install_extras.ps1`. `-NoVoices` skips it. `launch_offline.ps1` starts the server with the game and stops it afterwards, `-Speech 0` turns it off.
- Dedicated server: run `pocket-tts serve --host 127.0.0.1 --port 8123` on the same machine.
- Without the server everything else works. Bots then use chat and the radio.

The server needs about 750 MB of memory. A call takes roughly one second to make.

## Who gets which voice

`voices.json` lists several voices per personality. The caller chooses first, nobody in a team gets the voice of a teammate, and the name of the bot shifts the pitch a little.

```json
"igl_captain": [{ "voice": "george", "pitch": 1.0, "gain": 1.05, "mic": 0.2 }]
```

`pitch` 1.0 is the original, `gain` the loudness, `mic` how cheap the headset sounds (0 to 1). Allowed names are the built-in voices of Pocket TTS. Please do not clone the voice of a real person without permission.

## Place names

`places.json` maps the area names of a map to what players call them. Add your own map with its name as the key.

## Commands

| Command | Effect |
|---|---|
| `humanbots_tts 0` / `1` | AI voices off / on (default on) |
| `humanbots_tts test` | Also speaks when no human is on the team and writes every line to the log |
| `humanbots_tts status` | Connection, number of lines, average time, errors |
| `humanbots_tts say <slot> <text>` | One bot says this text |
| `humanbots_voice 0` | All voicelines off, radio included |
