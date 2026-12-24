# HumanNades

Fork of [CS2-Bot-NadeSystem](https://github.com/ed0ard/CS2-Bot-NadeSystem) at commit 7605f27, licence AGPL-3.0 (see LICENSE). Changed in December 2026 by Manatros.
It is a separate plugin. HumanBots (MIT) only talks to it through server commands.

Changes:
- HE grenades, molotovs, flashes and smokes use the last place where the team saw or heard an enemy (at most 8 seconds old). The original used the real position of every enemy.
- Heard positions are blurred by up to 250 units.
- Preparation throws: one roll per bot and lineup every 20 seconds, without any known enemy.
- `bot_nades_plan <t|ct> x y z radius seconds weight%` makes throws near a planned target more likely.
- Revenge grenades go to the believed position, one at a time, against bots and humans alike.
- Log line `[HumanNades] throw type= team= reason= dist_enemy=`. `dist_enemy` is only for tests.
