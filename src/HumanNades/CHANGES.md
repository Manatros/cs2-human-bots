# HumanNades

Fork of [CS2-Bot-NadeSystem](https://github.com/ed0ard/CS2-Bot-NadeSystem) at commit 7605f27, licence AGPL-3.0 (see LICENSE). Changed in December 2026 by Manatros.
It is a separate plugin. HumanBots (MIT) only talks to it through server commands.

Changes:
- HE grenades, molotovs, flashes and smokes use the last place where the throwing bot saw or heard an enemy (at most 8 seconds old). Without HumanBots the whole team shares this. The original used the real position of every enemy.
- Heard positions are blurred by up to 250 units.
- `bot_nades_hear <slot> <step range> <gunfire range> <position error>` gives a bot the ears of its rank. HumanBots sends it every round. Without it the range of the game event counts, as before.
- `bot_nades_tell <slot> <speaker slot, -1 = radar> <enemy slot> <delay ms>` lets a bot use what a teammate called or what the radar shows. HumanBots decides by rank who gets it.
- Shift-walking makes no sound.
- Preparation throws: one roll per bot and lineup every 20 seconds, without any known enemy.
- `bot_nades_plan <t|ct> x y z radius seconds weight%` makes throws near a planned target more likely.
- `bot_nades_throw <slot> <lineup id> [reason]` orders one certain lineup, e.g. the smokes of an execute. The bot must stand there, face the right way and pay for it. The answer is logged as `[HumanNades] order slot= type= reason= result=`.
- `bot_nades_prep <t|ct> <percent>` lowers the random preparation throws of a team that has planned grenades.
- The rules of a player count for every throw: one smoke, one HE, one molotov and two flashes, four in all. He needs time to draw, throw and switch back, and he must stand at the place. Up to 52 units away the lineup is exact. Up to 110 units away the grenade leaves his own hand, so it lands beside the target.
- Grenades in the bag are thrown first and cost nothing more. Without one the bot pays from the money he had at the end of the freeze time.
- `bot_allow_grenades` is 0 while a round is live. The game's own bot code does not throw the grenades that are meant for the lineups.
- Revenge grenades go to the believed position, one at a time, against bots and humans alike.
- `[HumanNades] cost ...` every five rounds: time per server tick, measured with `src/Shared/CostMeter.cs` (MIT).
- The plugin compiles its code in the background while loading (`src/Shared/WarmUp.cs`, MIT), so the first grenades do not freeze the server.
- Flashes stay in the hand if teammates or the thrower would be blind for longer than it is worth: expected seconds from distance, view and free line to the burst, with the place he runs to. Checked before the draw and before the release. Log line `[HumanNades] flash held team= reason= self= mates= enemies=`.
- Log line `[HumanNades] throw type= team= reason= dist_enemy=`. `dist_enemy` is only for tests.
