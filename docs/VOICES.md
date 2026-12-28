# AI voices

Bots talk over the normal team voice channel. You see the speaker icon and hear the call, without reading chat.

## Recorded voices

The main voices are recordings. Eight voices speak the team lines of the dialogue packs in natural sentences. The files lie in `voicebank/` in the plugin folder, one `.hvb` file per voice. The game only plays them: no speech server, no computing time.

- `voicebank.json` says which personality takes which voice.
- Names and numbers are not recorded ("{hp} hp" becomes "he's really low"). Places have a fixed set of calls each.
- A line without a recording is only typed, or a radio command is used.
- Easter egg: two joke voices, an anime hero and a stage actor. Now and then a plan or a bit of small talk comes from them, never an important call. `humanbots_tts egg 0` turns it off.
- `tools/voicebank.py` makes the recordings with Gemini TTS and your own key. The steps are in the head of the file.

The anime easter egg's 95 clips passed transcription checks and were packed into the isolated test voicebank on 2026-12-26. They have not been installed in the sandbox.

Without `voicebank/` the plugin uses the live speech described below.

## How live speech works

1. The dialogue engine picks a line that fits the situation (`src/HumanBots/dialogue/*.json`).
2. The text goes to a speech server on your own computer ([Pocket TTS](https://github.com/kyutai-labs/pocket-tts), 127.0.0.1:8123, CPU only). No text leaves the computer.
3. HumanBots picks a tone for the situation (calm, firm, urgent, hyped, annoyed, quiet). The tone sets speed, compression and loudness while preserving the original pitch and intonation. Then it adds the microphone sound, packs the audio as Opus and sends it as voice data of that bot.
4. Every line is kept in a cache with up to three recordings, so a repeated call costs almost nothing and does not sound like a copy.

One bot per team talks at a time. The caller goes first, and a call that comes too late is dropped. A bot that dies in the middle of a sentence stops there. Dead bots can still give a short last info, like in chat.

## Setup

- Windows: `installer/install_sandbox.ps1` installs it (about 190 MB for the model). For an existing sandbox run `installer/install_extras.ps1`. `-NoVoices` skips it. `launch_offline.ps1` starts the server with the game and stops it afterwards, `-Speech 0` turns it off.
- Dedicated server: run `nice -n 10 env RAYON_NUM_THREADS=1 pocket-tts serve --host 127.0.0.1 --port 8123 --language english_18m_refl_2026-10 --quantize` on the same machine.
- Without the server everything else works. Bots then use chat and the radio.

The server needs about 110 MB of memory. A new call takes well under a second to make.

## Performance

The speech is made by the processor the game runs on. Up to 1.6.0 the server ran with its default settings: one sentence took 4 to 6 cores at once, and the game stuttered while a bot started to talk. Now it gets one thread, a smaller model with 8 bit weights and a priority below the game. Measured on a 2.7 second sentence with the large model: 2.6 s of processor time with the defaults, 0.7 s with one thread and 8 bit weights. The small model needs about a third of that.

- `humanbots_perf status` shows late server ticks (`hitches`), how many of them happened while speech was made (`voice_hitches`) and what each part of the plugin costs per call. One such line per round goes to the log, `humanbots_perf 0` turns it off.
- `installer/voice_server.ps1 -Start -Model english` takes the large model, `-Threads 2` gives the server more cores.

### Latest in-game test (2026-12-26)

The `voiceperf3` off/bank attempt produced no usable measurements: CS2 exited during launch because the Steam client was not running. No FPS, P1, hitch or voice samples were captured. The test copy was restored; do not treat this attempt as a performance result.

## Who gets which voice

`voices.json` lists several voices per personality. The caller chooses first, nobody in a team gets the voice of a teammate, and the bot name has no effect on pitch.

```json
"igl_captain": [{ "voice": "javert", "pitch": 1.0, "gain": 1.05, "mic": 0.15 }]
```

The legacy `pitch` field is accepted but ignored. `gain` controls loudness and `mic` how cheap the headset sounds (0 to 1). Allowed names are the built-in voices of Pocket TTS. Please do not clone the voice of a real person without permission.

## Place names

`places.json` maps the area names of a map to what players call them. Add your own map with its name as the key.

## Commands

| Command | Effect |
|---|---|
| `humanbots_tts 0` / `1` | AI voices off / on (default on) |
| `humanbots_tts test` | Also speaks when no human is on the team and writes every line to the log |
| `humanbots_tts status` | Connection, number of lines, average time, errors |
| `humanbots_tts say <slot> <text>` | One bot says this text |
| `humanbots_tts egg <percent>` | How often a line that a joke voice also knows comes from it (default 10) |
| `humanbots_perf status` / `reset` / `0` / `1` | What the plugin costs, late ticks; log line per round off / on (default on) |
| `humanbots_voice 0` | All voicelines off, radio included |
