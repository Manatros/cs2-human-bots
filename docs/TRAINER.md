# Offline Competitive Trainer, Position Calling & Fair-Play Rules

HumanBots is designed to let you train competitive 5v5 Counter-Strike 2 offline against and alongside rank-authentic bots that play by the exact same rules as human players.

## 1. Strict Human-Rule Parity

- **Normal senses & information (`humanbots_senses fair`, default):** Reverts CS2-Bot-Improver engine cheats (global hearing of footsteps/gunfire, global bomb pickup/beep hearing, instant global planted-site knowledge for CTs, 360-degree always-noticing vision, sniper spread/zoom bypasses, and unsteady-view shooting). Bots only act on what they saw, heard within their rank's earshot, spotted on the radar, or were told by a teammate.
- **No cross-team strategy leaks:** T and CT plans are strictly isolated. CTs hold balanced default setups (`setups/<map>.json`) and only rotate on information they actually observe.
- **Real human grenade cycle (`HumanNades`):**
  - Strict CS2 per-bot inventory caps in every mode (`1 smoke`, `1 HE`, `1 molotov/inc`, max `2 flashes`, max `4` total including carried grenades and decoys).
  - Real buy-time cash deduction (no free grenades past spend caps; owning a real grenade consumes it without double-charging).
  - Real throw vulnerability: `0.65 s` draw & pin-pull (attack suppressed, grenade equipped, bot stands still) -> release within `52 u` of the bot's hand/eye while facing the throw direction -> `0.85 s` rifle re-equip.
  - All impossible instant/cheat grenades (defuse smoke/flash, plant smoke, molotov-escape smoke, retaliation HE, 2 s teammate flash immunity, non-detonating decoy loop) are removed.
- **Critically damped look physics (`LookPhysics`):** Human-bounded angular acceleration (`LookAccelNormal` / `LookAccelAtk`) and braking-safe critical damping (`zeta >= 1.03`) eliminate the CS2 360-degree orbital spin-trap across every rank, while continuous steady gaze control keeps bots watching expected angles instead of whipping randomly.
- **Bulletproof-glass detector:** Stationary bots firing 6+ tightly aimed (`< 4.5°`) 0-damage shots at a visible enemy behind solid non-penetrable glass stop wasting ammo and reposition.

## 2. Position Calling & MOBA-Style Lane Yielding

- **Bots announce their positions:** At round start, CT bots call out their assigned zone (`A`, `mid`, `B`) according to rank communication habits so you can play around them.
- **Claim your own position:**
  - Commands: `!play a|b|mid`, `!hold a|b|mid`, `!pos a|b|mid`, `!im a|b|mid` (add `match` to lock it for the half, or `clear` to reset).
  - Natural team chat (no `!` required): `"i go b"`, `"im a"`, `"playing mid"`, `"ich geh b"`.
  - CT bots reserve your slot when assigning setups so they fill the remaining zones instead of double-stacking with you.
- **Silent MOBA lane-yielding:** If you walk into a crowded CT zone without calling it while another site is under-covered, a flexible bot notices after a rank-dependent delay (`5.5 s` at 5k -> `1.2 s` at 25k+) and rotates to the open site (`25%` at 5k -> `78%` at 15k -> `97%` at 25k+), calling out the swap.

## 3. Taking IGL Lead & Offline Coach

- **Leadership commands:** `!a`, `!b`, `!mid`, `!rush a|b`, `!default`, `!fake a|b`, `!split a|b`, `!flash`, `!smoke`, `!eco`, `!force`, `!save`, `!drop`, `!auto` (plus pings and CS2 radio/chat wheel).
- **Leadership reward:** Non-ego teammates follow explicit human calls reliably (`100%`), and ego bots rally noticeably better (`58%` at 5k -> `92%` at 25k) than on bot-only calls.
- **Offline Coach (`!coach on|brief|off`, `!review`, `humanbots_coach`):**
  - Non-intrusive end-of-round feedback (at most one concise note when relevant) covering team economy discipline, double-stacking, isolated/untradeable deaths, team flashes, and IGL win-rate impact.
  - Type `!review` at any time for a match summary and rank-specific tips on how to climb out of your current bracket.

## 4. Twelve Per-Bot Skills Within Each Rank Budget

Every bot rolls 12 skills inside the same Elo budget (`humanbots_skills` to inspect):
- **Tapping** (first-bullet precision, crisp 1–3 round rifle taps/bursts) vs **Spray** (recoil stability, longer controlled sprays)
- **Utility** (smoke/flash/opening-nade priority and flash turns)
- **Aim, Reaction, Movement, Crosshair, GameSense, Positioning, Teamplay, Composure, Learning**

Real human first-contact angles can be extracted from CS2 `.dem` replays into `angles/<map>.json` (`tools/botrun/spin_and_angles.py extract`), and bots continue refining them during playtests.
