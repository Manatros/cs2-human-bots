using System.Globalization;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Memory;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// The part of a bot that expects things: where somebody will appear, how he reacts when he is right or wrong,
// and when a place is burnt. The rules are in Anticipation.cs, SkillRules.cs and AngleMemory.cs.
// He only uses what he saw, heard or was told, and angles that bots met enemies at before.
internal sealed class BrainState
{
    public int Owner; // user id: a slot can get another bot
    public List<Expectation> Mind = new();
    public List<Expectation> OldMind = new(); // what he thought before the enemy was on his screen
    public float MindAt;
    public int GazeId;
    public float HeldBefore;                  // how far his view was off the direction he holds
    public float GazeSince, GazeUntil, NextThinkAt, NextAttentionAt;
    public readonly Dictionary<int, (Vector3 From, Vector3 At, float Until, bool Clear)> Lines = new();
    public bool Attentive;
    public bool Ready;                        // waits at an angle with the crosshair on it
    public Vector3 GazeAt;
    public Vector3 GazeTarget;                // the same without the error of his crosshair
    public IReadOnlyList<KnownAngle> Open = []; // lines without a wall from where he is
    public bool WasRunning;
    public float NextWallAt;                  // when he checks again whether he stares at a wall
    public int WalledId = -1;                 // this angle is behind a wall from where he stands
    public float WalledUntil, NextWalledAt;

    public float React = 1f, Focus = 1f;      // factors on the round profile, applied by RefreshProfile
    public int Enemy = -1;                    // contact in progress
    public float ContactAt = -99f, LastSeenAt = -99f;
    public Vector3 ContactFrom, ContactPos, LastPeek;
    public bool PeekPending;
    public ContactKind Kind;
    public bool Shot, WaitingForCone;
    public float ConeAt = -1f, Click;         // when the crosshair was on him, and how long the finger needs from there
    public Observation LastTrack = new(-1, default, -99, default);
    public Bearing? Sound;
    public HeardPlace? Heard;                 // where the last sound he turned to came from
    public float NextSoundAt;
    public float LastBearingAt = -99f;
    public bool Watched;                      // plays without the brain, only measured for comparisons
    public readonly Dictionary<int, float> Met = new(); // enemy slot -> last time he was visible
    public readonly Dictionary<int, (float First, float Last)> Sighted = new(); // enemy slot -> this sighting

    public float NextLeaveAt, SettledAt, NextWalkAt;
    public bool CheckedPlace;
    public bool HasSteadyGaze;                // holds current angle lazily instead of handing back to native CS2 spinning
    public readonly Trail Trail = new();      // where he really runs
    public bool Running => Trail.Running;
    public readonly GazeGate Gate = new();

    // For the log: who turned the head. One sample every 8 ticks, like the demo analysis.
    public readonly float[] Yaws = new float[5];
    public int YawCount;
    public float NextYawAt;
    public string LookReason = "none";
    public Vector3 LookPoint;

    // Bulletproof-glass / blocked-shot detector: stops bots from dumping mags into non-penetrable glass (e.g. elevator).
    public int GlassEnemy = -1;
    public int GlassDryShots;
    public float GlassFirstShotAt;
    public float GlassLastHitAt = -99f;
}

public sealed partial class HumanBotsPlugin
{
    private enum BrainMode { Off, On, StartT, StartCt }


    private const float NewContactAfter = 1.5f;
    private const int HeardId = 3_000_000;
    private const int LookMedium = 1, LookHigh = 2; // PriorityType of the game's bot code

    private BrainMode _brainMode = BrainMode.On;
    private bool _brainLog;
    private readonly Dictionary<int, BrainState> _brains = new();
    private readonly TeamClearMemory _clearMem = new();
    private readonly Dictionary<int, float> _nextTeammateAngleCheck = new();
    private int _sectorSplits, _startleShots, _peekEdgeHolds;
    private readonly AngleMemory _noAngles = new();
    private AngleMemory? _angles;
    private string _anglesMap = "";
    private bool _anglesLocked;
    private int _lookOffset = -1; // -1 = not checked yet, -2 = unknown layout
    private readonly Dictionary<(RankTier Tier, ContactKind Kind), List<float>> _shotTimes = new();
    private readonly int[] _contactKinds = new int[3];
    private int _gazes, _relocations, _quietWalks, _glassAborts, _floorLooks, _wallLooks, _wallFixed, _wallAngles;
    private float _traceAgainAt; // after a series of failures the ray test pauses until then
    private long _traceFails;    // all failures, never reset
    private int _traceErrors, _blockedLines;

    private void RegisterBrain()
    {
        RegisterListener<Listeners.OnTick>(() => Measured(nameof(OnBrainTick), OnBrainTick));
        RegisterListener<Listeners.OnTick>(() => Measured(nameof(OnAirTick), OnAirTick));
        RegisterListener<Listeners.OnMapEnd>(SaveAngles);
        On<EventWeaponFire>((e, _) => { NoteBrainShot(e.Userid); return HookResult.Continue; });
        On<EventPlayerHurt>((e, _) => { NoteBrainHurt(e.Attacker, e.Userid); return HookResult.Continue; });
        On<EventPlayerDeath>((e, _) => { NoteBrainDeath(e.Userid, e.Attacker, e.Headshot); return HookResult.Continue; }, HookMode.Pre);
        On<EventRoundEnd>((e, _) => { NoteBrainRoundEnd(e.Winner); return HookResult.Continue; });
    }

    // ==================================================================
    // Skills
    // ==================================================================

    // For comparisons one team plays with it and the other one without. The team keeps it after halftime.
    private bool BrainOn(BotIdentity id) => _brainMode switch
    {
        BrainMode.On => true,
        BrainMode.StartT => id.OriginCt == false,
        BrainMode.StartCt => id.OriginCt == true,
        _ => false
    };

    private bool BrainOn(BotRoundState st) => _identities.TryGetValue(st.Slot, out var id) && BrainOn(id);

    private SkillSet SkillsOf(BotIdentity id)
    {
        int elo = RankOf(id).Elo;
        if (!BrainOn(id)) return SkillRules.Flat(elo);
        if (id.Skills is { } known && known.Elo == elo) return known;
        id.Seed = _rng.Next();
        id.Skills = SkillRules.Roll(elo, id.Role, _rng, BiasOf(id.Personality), id.FormDelta);
        Log($"skills {id.PlayerName} rank={RankOf(id).Id} role={id.Role} char={id.Personality.Id} total={(int)MathF.Round(id.Skills.Total * 100)} {id.Skills.Describe()}");
        return id.Skills;
    }

    // The old flat bonuses of a personality become a strong side. The budget of the rank makes him pay for it somewhere else.
    private static Dictionary<Skill, float> BiasOf(PersonalitySpec p)
    {
        var bias = new Dictionary<Skill, float>
        {
            [Skill.Aim] = p.SkillDelta / 10f + (1f - p.FocusScale) * 1.1f,
            [Skill.Tapping] = (float)(1.0 - p.BurstScale) * 1.4f + (1f - p.FocusScale) * 0.8f,
            [Skill.Spray] = (float)(p.BurstScale - 1.0) * 1.2f,
            [Skill.Reaction] = -p.ReactionDelta * 15f,
            [Skill.Movement] = (float)(p.StrafeDuelScale + p.JiggleScale - 2.0) * 0.4f,
            [Skill.Composure] = (float)(p.ClutchScale - 1.0) * 0.8f,
        };
        foreach (var (name, value) in p.SkillBias)
            if (Enum.TryParse<Skill>(name, ignoreCase: true, out var s)) bias[s] = bias.GetValueOrDefault(s) + value;
        return bias;
    }

    private static readonly string[] Ladder = ["c_s2", "p5k", "p10k", "p15k", "p20k", "p25k", "pro"];

    // A calibrated value as the average player of that Elo has it.
    // Below the lowest and above the highest rank the line goes on, otherwise weak sides of a silver would cost nothing.
    private static float ValueAt(int elo, Func<RankSpec, float> value)
    {
        int i = 1;
        while (i < Ladder.Length - 1 && elo > Ranks[Ladder[i]].Elo) i++;
        RankSpec low = Ranks[Ladder[i - 1]], high = Ranks[Ladder[i]];
        float a = value(low), b = value(high), f = (elo - low.Elo) / (float)(high.Elo - low.Elo);
        // The values differ by factors, not by steps, so the way between two ranks is a factor too.
        return a > 0f && b > 0f ? a * MathF.Pow(b / a, f) : MathF.Max(0f, SkillRules.Mix(a, b, f));
    }

    // The value of the own rank, moved by how much better or worse he is in this skill.
    private static float Skilled(RankSpec rk, SkillSet skills, Skill skill, Func<RankSpec, float> value)
    {
        if (skills.IsFlat) return value(rk);
        float own = ValueAt(rk.Elo, value), his = ValueAt(skills.EloOf(skill), value);
        return own > 1e-4f ? value(rk) * his / own : value(rk) + his - own;
    }

    // Replaces the skill part of the round profile. Personality and form are already inside the skill set.
    // Tapping drives initial first-shot precision & interval; Spray drives sustained recoil decay & offset;
    // LookPhysics guarantees critically damped look springs and human angular acceleration (no orbital spin).
    private void ApplySkills(ref BotProfilePatch p, BotRoundState st, float react)
    {
        var (rk, sk) = (st.Rank, st.Skills);
        p.Skill = Math.Clamp(Skilled(rk, sk, Skill.Aim, r => r.Skill), 5f, 100f);
        p.ReactionTime = st.BaseReact = LookPhysics.Reaction(Skilled(rk, sk, Skill.Reaction, r => r.ReactionTime) * react);
        p.AttackDelay = st.BaseAttackDelay = Math.Clamp(Skilled(rk, sk, Skill.Reaction, r => r.AttackDelay) * react * 0.5f, 0f, 0.075f);
        p.AimFocusInitial = st.BaseFocus = Math.Max(0.5f, Skilled(rk, sk, Skill.Tapping, r => r.AimFocusInitial));
        p.AimFocusDecay = Skilled(rk, sk, Skill.Spray, r => r.AimFocusDecay);
        p.AimFocusOffsetScale = Skilled(rk, sk, Skill.Spray, r => r.AimFocusOffsetScale);
        p.AimFocusInterval = Skilled(rk, sk, Skill.Tapping, r => r.AimFocusInterval);
        var spring = LookPhysics.ForElo(sk.EloOf(Skill.Crosshair), sk.EloOf(Skill.Aim));
        p.LookAccelNormal = spring.AccelNormal;
        p.LookStiffNormal = spring.StiffNormal;
        p.LookDampNormal = spring.DampNormal;
        p.LookAccelAtk = spring.AccelAtk;
        p.LookStiffAtk = spring.StiffAtk;
        p.LookDampAtk = spring.DampAtk;
    }

    // ==================================================================
    // Round and map
    // ==================================================================

    private AngleMemory Angles
    {
        get
        {
            if (_angles != null && _anglesMap == Server.MapName) return _angles;
            SaveAngles();
            _anglesMap = Server.MapName;
            _angles = new AngleMemory();
            _anglesLocked = false;
            string path = AnglesPath(_anglesMap);
            try
            {
                if (File.Exists(path))
                {
                    var known = new AngleMemory();
                    Log($"angles: {known.Load(File.ReadAllText(path))} places known on {_anglesMap}");
                    _angles = known;
                }
            }
            catch (Exception ex)
            {
                // Never write over a file that could not be read, unless a copy is safe.
                try { File.Copy(path, path + ".bak", overwrite: true); }
                catch (Exception) { _anglesLocked = true; }
                Log($"WARNING angles of {_anglesMap} not read, {(_anglesLocked ? "nothing is saved on this map" : "copy kept as .bak")}: {ex.Message}");
            }
            if (Book is { } book)
            {
                int seeded = _angles.SeedFromBook(book);
                if (seeded > 0) Log($"angles: seeded {seeded} standard hold angles from setups/{book.Map}.json");
            }
            return _angles;
        }
    }

    private string AnglesPath(string map) => Path.Combine(ModuleDirectory, "angles", Path.GetFileName(map) + ".json");

    private void SaveAngles() => SaveAngles(wait: true);

    private Task<string?>? _savingAngles; // the message of the failure, null = written
    private AngleMemory? _savedAngles;

    // During a match the text and the file are made beside the game thread. At the end of a map it waits for them.
    private void SaveAngles(bool wait)
    {
        if (!wait && _savingAngles is { IsCompleted: false }) return;
        FinishSaving();
        if (_angles is not { Changed: true } || _anglesLocked || _anglesMap.Length == 0) return;
        string path = AnglesPath(_anglesMap);
        var text = _angles.Snapshot();
        _savedAngles = _angles;
        _angles.MarkSaved();
        _savingAngles = Task.Run(() =>
        {
            try
            {
                string temp = path + ".tmp";
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllText(temp, text());
                File.Move(temp, path, overwrite: true);
                return null;
            }
            catch (Exception ex) { return ex.Message; }
        });
        if (wait) FinishSaving();
    }

    private void FinishSaving()
    {
        if (_savingAngles?.GetAwaiter().GetResult() is { } problem)
        {
            Log($"WARNING angles not saved: {problem}");
            _savedAngles?.MarkSaved(false);
        }
        _savingAngles = null;
    }

    // Before the profiles of the new round exist, so the side comes from the player.
    private void BrainRoundStart(List<CCSPlayerController> bots)
    {
        _brains.Clear(); _corners.Clear(); _jumps.Clear(); _fields.Clear();
        _clearMem.Clear(); _nextTeammateAngleCheck.Clear();
        ForgetCovers();
        PreparePrediction();
        // The warmup and a restart are not part of the match.
        if (CommGameRules() is { TotalRoundsPlayed: 0 }) BrainMatchReset();
        foreach (var bot in bots)
            if (_identities.TryGetValue(bot.Slot, out var id)) id.Reads.NextRound(bot.Team == CsTeam.CounterTerrorist);
        if (_roundNo % 3 == 0) SaveAngles(wait: false);
        if (_roundNo > 1 && _roundNo % 6 == 0) LogBrainStats();
    }

    private void BrainMatchReset()
    {
        _brains.Clear(); _corners.Clear();
        _sightFrame.Clear();
        _sightTick = -1;
        foreach (var id in _identities.Values) id.Reads = new MatchReads();
        _shotTimes.Clear();
        Array.Clear(_contactKinds);
        _gazes = _relocations = _quietWalks = _stillSamples = _stillTurns = _floorLooks = _wallLooks = _wallFixed = _wallAngles = _blockedLines = _airBack = _airOther = _airKnocks = _airTurns = _airKept = 0;
        _jumpsMade = _jumpsStanding = _jumpsNowhere = _unstuckSteps = _unstuckWays = 0;
        _soundLooks = _soundKept = _soundLost = _emerges = 0;
        _turnsBy.Clear();
        _traceErrors = 0;
        _traceAgainAt = 0f;
    }

    // Dead or gone: whoever plays in this slot next starts with a fresh view.
    private void ForgetView(int slot)
    {
        _brains.Remove(slot);
        _air.Remove(slot);
        _coverWatch.Remove(slot);
        _corners.Remove(slot);
        _jumps.Remove(slot);
        _clearMem.ForgetSlot(slot);
        _nextTeammateAngleCheck.Remove(slot);
    }

    private BrainState BrainOf(int slot)
    {
        int owner = _identities.GetValueOrDefault(slot)?.UserId ?? -1;
        if (_brains.TryGetValue(slot, out var known) && known.Owner == owner) return known;
        _corners.Remove(slot);
        var b = _brains[slot] = new BrainState { Owner = owner };
        b.Gate.Begin(Server.CurrentTime, _rng);
        return b;
    }

    // ==================================================================
    // Every tick: contacts. Ten times a second: thinking.
    // ==================================================================

    private void OnBrainTick()
    {
        if (_round.Count == 0 || _roundLiveAt <= 0f || _brainMode == BrainMode.Off || !IsEnabled || _api == null) return;
        float now = Server.CurrentTime;
        AcceptPrediction();
        int tick = Server.TickCount, ordinal = -1;
        foreach (var (slot, st) in _round)
        {
            ordinal++;
            if (this.IsObjectiveBusy(slot) || !_identities.TryGetValue(slot, out var id)) continue;
            bool on = BrainOn(id);
            if (!on && !_brainLog) continue;
            var bot = Utilities.GetPlayerFromSlot(slot);
            if (bot is not { IsValid: true, IsBot: true, PawnIsAlive: true } || bot.HasBeenControlledByPlayerThisRound
                || bot.PlayerPawn.Value is not { IsValid: true, Bot: { } brain } pawn || PositionOf(bot) is not { } pos) continue;
            var b = BrainOf(slot);
            b.Watched = !on;
            try
            {
                var eye = pos with { Z = pos.Z + pawn.ViewOffset.Z };
                WatchContact(st, id, b, bot, pawn, brain, eye, now);
                if (on) NoteTurn(st, b, pawn, brain, now);
                bool holdingPeek = on && HoldRecentPeek(st, b, bot, pawn, brain, eye, now);
                if (on && !holdingPeek) GuardView(st, b, bot, pawn, brain, pos, eye, now);
                if (on) WalkCorner(st, pawn, brain, now);
                if (!on || holdingPeek || now < b.NextThinkAt || !Anticipation.Due(tick, ordinal, _round.Count)) continue;
                Think(st, id, b, bot, pawn, brain, pos, eye, now);
            }
            catch (Exception ex)
            {
                b.NextThinkAt = now + 5f;
                Log($"WARNING brain failed for slot {slot}: {ex.Message}");
            }
        }
    }

    // The engine reports an enemy after the reaction time of the profile. That was already shortened if he was waiting for
    // somebody, so only the surprise is left to add here.
    private void WatchContact(BotRoundState st, BotIdentity id, BrainState b, CCSPlayerController bot, CCSPlayerPawn pawn, CCSBot brain, Vector3 eye, float now)
    {
        if (!brain.IsEnemyVisible || brain.Enemy.Value is not { IsValid: true, AbsOrigin: { } o } enemyPawn ||
            enemyPawn.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } enemy)
        {
            EndLostContact(st, id, b, bot, pawn, brain, now);
            return;
        }

        LineStatus contact = ContactLine(bot, enemy);
        var at = new Vector3(o.X, o.Y, o.Z);
        var head = at with { Z = at.Z + enemyPawn.ViewOffset.Z };
        bool spraying = st.Shots >= 1 && now - st.LastShotAt < 0.28f;
        if (!b.Watched && contact != LineStatus.Unknown && ActiveWeapon(bot) is { } gun && IsKnownWeapon(gun))
        {
            // During an active spray, recoil compensation pulls EyeAngles below chest height; do not cut off the spray
            // on bullet 2 because the aim ray touches low cover while recoiled bullets still hit the target.
            LineStatus aim = contact == LineStatus.Clear && !spraying ? ContactAimLine(pawn, eye, head, enemyPawn) : LineStatus.Unknown;
            if (VisibilityRules.HoldFire(contact, aim))
            {
                try { _api!.SuppressUsercmd(st.Slot, InAttack, RealMs(VisibilityRules.FireHoldSeconds)); }
                catch (Exception ex) { WarnApi("SuppressUsercmd/Sight", st.Slot, ex); }
            }
        }
        if (contact != LineStatus.Clear)
        {
            EndLostContact(st, id, b, bot, pawn, brain, now);
            return;
        }

        bool fresh = now - b.Met.GetValueOrDefault(enemy.Slot, -99f) > NewContactAfter;
        bool fighting = now - b.LastSeenAt < 0.4f; // busy with somebody already: no second surprise
        b.Met[enemy.Slot] = b.LastSeenAt = now;
        b.Enemy = enemy.Slot;
        b.ContactPos = at;
        b.LastPeek = head;
        b.PeekPending = true;
        b.LastTrack = b.LastTrack.See(enemy.Slot, at, now);
        _clearMem.InvalidateNear(st.IsCt, at, 360f, now);
        if (!fresh)
        {
            if (!b.Watched && b.WaitingForCone && !b.Shot)
            {
                float error = MathF.Min(GazeError(pawn, eye, head), GazeError(pawn, eye, head with { Z = head.Z - 16 }));
                bool panic = now - b.ContactAt >= LookPhysics.LongestAim;
                float coneFocus = st.BaseFocus * b.Focus;
                if (b.ConeAt < 0f && !LookPhysics.AwaitCone(error, LookPhysics.Width(Vector3.Distance(eye, head)), now - b.ContactAt, false, coneFocus)) b.ConeAt = now;
                b.WaitingForCone = !panic && LookPhysics.HoldTrigger(now, b.ConeAt, b.Click);
                if (b.WaitingForCone) _api!.SuppressUsercmd(st.Slot, InAttack, RealMs(0.018f));
            }
            return;
        }

        if (b.Watched)
        {
            if (fighting) return;
            (b.ContactAt, b.Shot) = (now, false);
            Log(FormattableString.Invariant($"contact slot={st.Slot} rank={st.Rank.Id} side={(st.IsCt ? "CT" : "T")} enemy={enemy.Slot} kind=Off off={GazeError(pawn, eye, head):0} dist={Vector3.Distance(eye, head):0}"));
            return;
        }
        var mind = now - b.MindAt >= 0.2f ? b.Mind : b.OldMind;
        float certainty = Anticipation.Certainty(eye, head, mind);
        float offGaze = GazeError(pawn, eye, head);
        float dist = Vector3.Distance(eye, head);
        var c = Anticipation.Contact(certainty, offGaze, st.Skills);

        Angles.Learn(eye with { Z = eye.Z - pawn.ViewOffset.Z }, st.IsCt, at);
        id.Reads.Met(at, SkillRules.Mix(0.15f, 0.8f, st.Skills[Skill.Learning]), diedToIt: false);
        id.Reads.Burn(eye, 0.35f);
        if (fighting) return;

        b.ContactAt = now;
        b.ContactFrom = eye;
        b.Kind = c.Kind;
        b.Shot = false;
        b.Ready = false;
        _contactKinds[(int)c.Kind]++;
        SetBrainFactors(st, b, c.Reaction, c.Focus, "contact");
        StopQuietWalk(st);

        // Counter-strafe before shot 1 when running with a precision weapon, scaled by Movement skill.
        float stopToShot = 0f;
        if (ActiveWeapon(bot) is { } w && MistakeRules.PrecisionWeaponMaxSpeed(w) is > 0f and var maxSpd
            && !st.KnifeLocked && !pawn.IsDefusing && pawn.BlindUntilTime <= now && CanStep(bot))
        {
            float speedRatio = pawn.AbsVelocity.Length2D() / maxSpd;
            if (speedRatio > 0.34f && _rng.NextDouble() < MistakeRules.CounterStrafeChance(st.Skills.EloOf(Skill.Movement)))
            {
                stopToShot = MistakeRules.StopToShotDelay(st.Skills.EloOf(Skill.Movement), speedRatio);
                StartBrake(st, pawn, MathF.Max(stopToShot + 0.03f, 0.09f), now);
            }
        }

        // Turn-gate: avoid firing mid-swing on large off-gaze turns unless panic-firing.
        bool panicFire = _rng.NextDouble() < MistakeRules.PanicTurnFireChance(st.Skills.EloOf(Skill.Aim), dist);
        float width = LookPhysics.Width(dist);
        float focusDeg = st.BaseFocus * b.Focus;
        float turnGate = LookPhysics.Travel(st.Skills.EloOf(Skill.Aim), offGaze, width, focusDeg);
        b.WaitingForCone = LookPhysics.AwaitCone(offGaze, width, 0, panicFire, focusDeg);

        // Humans click as the crosshair arrives (median 0 ms); engine AttackDelay already runs on top.
        b.Click = MathF.Min(0.018f, st.BaseAttackDelay * c.Reaction * 0.4f);
        b.ConeAt = b.WaitingForCone ? -1f : now;
        float suppressSec = LookPhysics.FirstShot(stopToShot, panicFire ? 0f : turnGate, b.Click, c.ExtraDelay);
        if (suppressSec > 0.02f)
        {
            try { _api!.SuppressUsercmd(st.Slot, InAttack, RealMs(suppressSec)); }
            catch (Exception ex) { WarnApi("SuppressUsercmd", st.Slot, ex); }
        }
        if (_brainLog)
            Log(FormattableString.Invariant($"contact slot={st.Slot} rank={st.Rank.Id} side={(st.IsCt ? "CT" : "T")} enemy={enemy.Slot} kind={c.Kind} certainty={certainty:0.00} off={offGaze:0} mind={mind.Count} delay={suppressSec:0.000} dist={dist:0}"));
    }

    private void EndLostContact(BotRoundState st, BotIdentity id, BrainState b, CCSPlayerController bot, CCSPlayerPawn pawn, CCSBot brain, float now)
    {
        if (b.Enemy < 0 || now - b.LastSeenAt < NewContactAfter) return;
        b.Enemy = -1;
        b.WaitingForCone = false;
        if (b.Watched) return;
        b.Ready = false;
        SetBrainFactors(st, b, 1f, 1f, "contact over");
        ConsiderLeaving(st, id, b, bot, b.ContactPos, killed: false, now);
        ConsiderCompulsiveReload(st, bot, pawn, brain, now);
    }

    private void StartBrake(BotRoundState st, CCSPlayerPawn pawn, float duration, float now) =>
        StartStep(st, pawn, new(-pawn.AbsVelocity.X, -pawn.AbsVelocity.Y), duration, now);

    // Presses the movement keys towards a direction in the world for a moment.
    private void StartStep(BotRoundState st, CCSPlayerPawn pawn, System.Numerics.Vector2 way, float duration, float now)
    {
        if (_api == null || st.BrakeHandle != 0 || st.Hold != HoldKind.None) return;
        var (fwd, left) = MistakeRules.BrakeInput(-way.X, -way.Y, pawn.EyeAngles.Y);
        if (MathF.Abs(fwd) < 0.05f && MathF.Abs(left) < 0.05f) return;
        if (!_arbiter.TryAcquire(st.Slot, BotResource.Movement, ArbPriority.EmergencyReflex, OwnBrake, duration + LeaseSlack, now, () => ReleaseBrake(st)))
            return;
        long id;
        try { id = _api.StartUsercmdMovement(st.Slot, fwd, left); }
        catch (Exception ex) { WarnApi("StartUsercmdMovement", st.Slot, ex); _arbiter.Release(st.Slot, BotResource.Movement, OwnBrake); return; }
        if (id <= 0) { _arbiter.Release(st.Slot, BotResource.Movement, OwnBrake); return; }
        st.BrakeHandle = id;
        st.BrakeUntil = now + duration;
        int gen = _roundGen;
        AddTimer(duration, () =>
        {
            if (gen == _roundGen && st.BrakeHandle == id) ReleaseBrake(st);
        }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void ReleaseBrake(BotRoundState st)
    {
        long id = st.BrakeHandle;
        st.BrakeHandle = 0;
        st.BrakeUntil = 0f;
        _arbiter.Release(st.Slot, BotResource.Movement, OwnBrake);
        if (id == 0 || _api == null) return;
        try { _api.CancelUsercmdMovement(st.Slot, id); }
        catch (Exception ex) { WarnApi("CancelUsercmdMovement", st.Slot, ex); }
    }

    private void ConsiderCompulsiveReload(BotRoundState st, CCSPlayerController bot, CCSPlayerPawn pawn, CCSBot brain, float now)
    {
        if (_api == null || now < st.NextCompulsiveReloadAt || st.Hold != HoldKind.None || st.KnifeLocked
            || st.ReloadCancelLocked || pawn.IsDefusing || pawn.BlindUntilTime > now || brain.IsEnemyVisible) return;
        var weapon = pawn.WeaponServices?.ActiveWeapon.Value;
        if (weapon == null || !weapon.IsValid) return;
        string name = ShortName(weapon.DesignerName);
        if (!BurstWeapons.Contains(name)) return;
        int maxClip = weapon.VData is { MaxClip1: > 0 } vd ? vd.MaxClip1 : 30;
        float ratio = weapon.Clip1 / (float)maxClip;
        st.NextCompulsiveReloadAt = now + 5f;
        if (_rng.NextDouble() >= MistakeRules.CompulsiveReloadChance(st.Skills.EloOf(Skill.Composure), ratio)) return;
        st.NextFakeReloadAt = MathF.Max(st.NextFakeReloadAt, now + 4f);
        try { _api.InjectUsercmd(st.Slot, InReload, RealMs(0.08f)); }
        catch (Exception ex) { WarnApi("InjectUsercmd", st.Slot, ex); }
    }

    private static float GazeError(CCSPlayerPawn pawn, Vector3 eye, Vector3 target) =>
        Anticipation.AngleBetween(eye, target, eye + AimDirection(pawn) * 100f);

    private static Vector3 AimDirection(CCSPlayerPawn pawn)
    {
        float pitch = pawn.EyeAngles.X * MathF.PI / 180f, yaw = pawn.EyeAngles.Y * MathF.PI / 180f;
        return new Vector3(MathF.Cos(pitch) * MathF.Cos(yaw), MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch));
    }

    private void SetBrainFactors(BotRoundState st, BrainState b, float react, float focus, string context)
    {
        if (MathF.Abs(b.React - react) < 0.02f && MathF.Abs(b.Focus - focus) < 0.02f) return;
        (b.React, b.Focus) = (react, focus);
        RefreshProfile(st, context);
    }

    private static bool HoldingGrenade(CCSPlayerController bot) =>
        ActiveWeapon(bot) is { } w && (w.Contains("grenade") || w.Contains("flashbang") || w.Contains("molotov") || w.Contains("decoy"));

    private void Think(BotRoundState st, BotIdentity id, BrainState b, CCSPlayerController bot, CCSPlayerPawn pawn, CCSBot brain, Vector3 pos, Vector3 eye, float now)
    {
        if (AimsAtCover(st.Slot, now) && !brain.IsEnemyVisible) return;
        bool busy = brain.IsEnemyVisible || now - st.LastShotAt < 0.6f || now - st.LastHurtAt < 0.6f || st.KnifeLocked || st.ViewToken != 0
            || HoldingGrenade(bot)
            || _nav.TryGetValue(st.Slot, out var throwing) && throwing.Mode == NavMode.Throw && (throwing.Holding || now >= throwing.ThrowAt - 2.6f)
            || st.Hold is HoldKind.FakePlant or HoldKind.FakeDefuse || pawn.IsDefusing || pawn.BlindUntilTime > now;
        float speed = pawn.AbsVelocity.Length2D();
        b.Trail.Add(new(pos.X, pos.Y));
        if (b.WasRunning && !b.Running) b.Gate.Stopped(now);
        b.WasRunning = b.Running;
        if (busy)
        {
            // Shot at by somebody he does not see: this is the one thing that is worth a turn right now.
            if (b.Sound is { Hit: true } && !brain.IsEnemyVisible && now - st.LastShotAt >= 0.25f && !st.KnifeLocked && st.ViewToken == 0 && !HoldingGrenade(bot)
                && st.Hold is not (HoldKind.FakePlant or HoldKind.FakeDefuse) && !pawn.IsDefusing && pawn.BlindUntilTime <= now
                && !(_nav.TryGetValue(st.Slot, out var lineup) && lineup.Mode == NavMode.Throw && lineup.Holding)
                && LookAtSound(st, b, pawn, brain, pos, eye, now)) return;
            // The game's own look-around would start as soon as nobody holds the view, also with a knife or a grenade in the hand.
            if (_lookOffset > 0) brain.InhibitLookAroundTimestamp = MathF.Max(brain.InhibitLookAroundTimestamp, now + 1f);
            if (st.KnifeLocked && b.Running && !brain.IsEnemyVisible && st.ViewToken == 0 && pawn.BlindUntilTime <= now && now - st.LastHurtAt >= 0.6f)
            {
                ThinkCorner(st, id, b, pawn, pos, eye, now); // with the knife out he runs most of his way
                LookAlongPath(st, b, pawn, brain, pos, now);
            }
            // With the knife out, or on the way to a grenade, he keeps his view too. Without this the game turned him around.
            else if ((st.KnifeLocked || _nav.TryGetValue(st.Slot, out var walk) && walk is { Mode: NavMode.Throw, Holding: false }) && !HoldingGrenade(bot) && !pawn.IsDefusing
                && st.Hold is not (HoldKind.FakePlant or HoldKind.FakeDefuse) && !brain.IsEnemyVisible && st.ViewToken == 0 && pawn.BlindUntilTime <= now && now - st.LastHurtAt >= 0.6f && now - st.LastShotAt >= 0.6f)
            {
                KeepSteadyGaze(st, b, pawn, brain, pos, speed, now);
                return;
            }
            else b.HasSteadyGaze = false; // after a fight he goes on from where he looks then, not from before
            b.GazeId = -1;
            b.GazeUntil = 0f;
            b.CheckedPlace = false;
            if (b.Enemy < 0) LoseReadiness(st, b); else b.Ready = false;
            StopQuietWalk(st);
            return;
        }

        ThinkCorner(st, id, b, pawn, pos, eye, now);
        // Mark the room cell the bot occupies (and the visible cone directly in front of him) clear for his own team.
        _clearMem.MarkCleared(st.IsCt, st.Slot, pos, now);
        if (!NoTrace && FreeAhead(eye, pawn.EyeAngles.Y, pawn) >= 200f)
        {
            float fwdRad = pawn.EyeAngles.Y * MathF.PI / 180f;
            _clearMem.MarkCleared(st.IsCt, st.Slot, pos + new Vector3(MathF.Cos(fwdRad) * 180f, MathF.Sin(fwdRad) * 180f, 0f), now);
        }
        // If a teammate steps into the angle this bot is watching expecting an enemy, drop that angle (and rare natural startle).
        if (b.HasSteadyGaze && !b.Running && CheckTeammateEnteredAngle(st, b, bot, pawn, pos, eye, now)) return;
        if (LookAtSound(st, b, pawn, brain, pos, eye, now)) return;
        if (LookEnded(brain)) b.GazeUntil = 0f; // the game dropped the look: take it again before it turns him somewhere
        else if (GameLooksAt(b, brain, out int prio) is { } spot)
        {
            float there = GazeGate.Wrap(YawTo(pos, spot) - pawn.EyeAngles.Y);
            // A noise behind a wall is no reason to stare at the wall. An open line next to it is.
            var line = ViewRules.Sightline(pos, spot with { Z = spot.Z - EyeHeight }, 0f, null, 99f, heard: true, b.Open, a => ClearLine(b, a, eye, now));
            if (prio <= LookMedium || line == null || CheckLine(pawn, eye, line.Value + Vector3.UnitZ * EyeHeight) != LineStatus.Clear || ViewRules.AtHisFeet(eye, spot) || !b.Gate.Allows(there, GazeCause.Fresh, now))
            {
                // The game looks around on its own while he walks, or he has just looked around and stays with his angle.
                ClearGameLook(brain);
                b.GazeUntil = 0f;
            }
            else
            {
                // He checks a noise. That is a turn like any other, and he finishes it.
                b.GazeTarget = b.GazeAt = line.Value;
                b.Gate.Turned(GazeGate.Wrap(YawTo(pos, b.GazeAt) - pawn.EyeAngles.Y), GazeCause.Fresh, now, _rng);
                ClearGameLook(brain);
                Look(st, b, brain, eye, b.GazeAt, LookHigh, now);
                (b.GazeId, b.GazeSince, b.GazeUntil) = (-1, now, now + 1.2f);
                b.HasSteadyGaze = true;
                b.LookReason = "noise";
                LoseReadiness(st, b);
                return;
            }
        }
        else if (b.LookReason is "noise" or "hit" && now < b.GazeSince + 1.0f) return;

        float sense = st.Skills[Skill.GameSense];
        if (now >= b.NextAttentionAt)
        {
            // Nobody concentrates all the time. When unfocused, hold a steady lazy angle instead of letting CS2 spin.
            b.Attentive = _rng.NextDouble() < SkillRules.Mix(0.55f, 0.99f, sense);
            b.NextAttentionAt = now + Between(2.0, 4.0);
        }

        (b.OldMind, b.Mind, b.MindAt) = now - b.MindAt >= 0.2f ? (b.Mind, BuildMind(st, id, b, pos, eye, now), now) : (b.OldMind, b.Mind, b.MindAt);
        if (!b.Attentive || b.Mind.Count == 0)
        {
            LoseReadiness(st, b);
            KeepSteadyGaze(st, b, pawn, brain, pos, speed, now);
            return;
        }

        // An enemy behind a wall: he counts on him and gets quiet, but his crosshair stays on the line where somebody can appear.
        var seen = b.Mind.Where(e => !e.Blind).ToList();
        if (b.Mind.FirstOrDefault(e => e.Blind) is { Weight: > 0f } hidden) ConsiderQuietWalk(st, b, Vector3.Distance(pos, hidden.Pos), speed, sense, now);
        int enemiesAlive = _cachedUnits.Count(u => u.IsCt != st.IsCt);
        bool confirmedLast = enemiesAlive == 1 && seen.Any(e => e.Fresh && e.Urgent);
        // Sector splitting at higher ranks: prefer angles not already covered by a nearby teammate unless confirmed last enemy.
        if (seen.Count > 1 && st.Rank.Elo >= 11000 && !confirmedLast)
        {
            var uncovered = seen.Where(e => !_clearMem.IsAngleCoveredByTeammate(st.IsCt, st.Slot, pos, e.Pos, now, st.Rank.Elo, confirmedLast)).ToList();
            if (uncovered.Count > 0 && uncovered.Count < seen.Count)
            {
                seen = uncovered;
                _sectorSplits++;
            }
        }
        // Skip routine habit checks on cells trusted-cleared by this bot or a trusted teammate.
        if (seen.Count > 1)
        {
            var uncleared = seen.Where(e => e.Fresh || !_clearMem.IsTrustedClear(st.IsCt, st.Slot, e.Pos, now, st.Rank.Elo, trustRoll: 0.35f)).ToList();
            if (uncleared.Count > 0) seen = uncleared;
        }
        int current = GazeGate.Current(seen, b.GazeId, eye, b.HasSteadyGaze ? b.GazeAt : null);
        int next = Anticipation.Gaze(seen, current, now - b.GazeSince, _rng, sense, eye);
        if (next < 0)
        {
            LoseReadiness(st, b);
            KeepSteadyGaze(st, b, pawn, brain, pos, speed, now);
            return;
        }
        var want = seen[next];
        // On the run he looks smoothly where he is going unless he has fresh intel or a strong angle ahead of him.
        float dist = Vector3.Distance(pos, want.Pos);
        if (b.Running)
        {
            float side = MathF.Abs(GazeGate.Wrap(YawTo(pos, want.Pos) - MathF.Atan2(b.Trail.Direction.Y, b.Trail.Direction.X) * 180f / MathF.PI));
            if (!GazeGate.WorthLookingOnTheRun(want, side, dist))
            {
                LoseReadiness(st, b);
                KeepSteadyGaze(st, b, pawn, brain, pos, speed, now);
                return;
            }
        }
        if (dist < 140f)
        {
            LoseReadiness(st, b);
            KeepSteadyGaze(st, b, pawn, brain, pos, speed, now);
            return;
        }

        // The angle was learned a few steps from here. From this very place a wall is in front of it.
        if (Walled(b, want, pawn, eye, now))
        {
            LoseReadiness(st, b);
            KeepSteadyGaze(st, b, pawn, brain, pos, speed, now);
            return;
        }

        // A far turn needs a reason and some time since the last one. Until then he keeps the angle he has.
        float turn = GazeGate.Wrap(YawTo(pos, want.Pos) - pawn.EyeAngles.Y);
        var cause = GazeGate.CauseOf(want);
        bool turned = next != current || !b.HasSteadyGaze || b.GazeId < 0 || Anticipation.AngleBetween(eye, b.GazeTarget, want.Pos) > 14f;
        if (turned && !b.Gate.Allows(turn, cause, now))
        {
            LoseReadiness(st, b);
            KeepSteadyGaze(st, b, pawn, brain, pos, speed, now);
            return;
        }
        if (!turned) b.GazeId = want.Id;
        else
        {
            b.Gate.Turned(turn, cause, now, _rng);
            b.LookReason = cause.ToString().ToLowerInvariant();
            b.GazeId = want.Id;
            b.GazeSince = now;
            b.GazeTarget = want.Pos;
            b.GazeAt = want.Pos + Anticipation.CrosshairError(st.Skills[Skill.Crosshair], dist, _rng);
            b.GazeAt.Z -= MistakeRules.PreaimLowOffsetUnits(st.Skills.EloOf(Skill.Crosshair));
            b.HasSteadyGaze = true;
            _gazes++;
        }
        if (turned || now > b.GazeUntil - 0.5f)
        {
            // Fresh intel gets LookHigh; routine habits use LookMedium so engine noise/grenade reactions can still interrupt.
            if (!Look(st, b, brain, eye, want.Pos, want.Fresh ? LookHigh : LookMedium, now)) { LoseReadiness(st, b); return; }
            b.GazeUntil = now + 1.8f;
        }
        _clearMem.ReportSector(st.IsCt, st.Slot, pos, GazeGate.Yaw(pos, want.Pos), want.Pos, now, confirmedLast);

        // Ready = he stands or creeps, and the crosshair waits at the right place.
        float off = GazeError(pawn, eye, want.Pos with { Z = want.Pos.Z + EyeHeight });
        bool ready = off < 9f && speed < 140f && want.Weight >= 0.18f;
        if (ready != b.Ready)
        {
            b.Ready = ready;
            var wait = ready ? Anticipation.Contact(MathF.Max(0.45f, Anticipation.Certainty(eye, want.Pos, b.Mind)), off, st.Skills) : new ContactResult(ContactKind.Known, 0f, 1f, 1f, 0f);
            SetBrainFactors(st, b, wait.Reaction, MathF.Min(1f, wait.Focus), "waiting");
        }

        if (want.Fresh) ConsiderQuietWalk(st, b, dist, speed, sense, now);
        ConsiderBurntPlace(st, id, b, bot, pos, speed, want.Pos, now);
    }

    private void LoseReadiness(BotRoundState st, BrainState b)
    {
        if (!b.Ready) return;
        b.Ready = false;
        SetBrainFactors(st, b, 1f, 1f, "not waiting");
    }

    // Prevents CS2's native UpdateLookingAround from whipping bots 180 deg randomly whenever they run or lose focus.
    // Uses LookMedium so high-priority engine noise/grenade reactions still take precedence.
    private void KeepSteadyGaze(BotRoundState st, BrainState b, CCSPlayerPawn pawn, CCSBot brain, Vector3 pos, float speed, float now)
    {
        if (b.Running) { LookAlongPath(st, b, pawn, brain, pos, now); return; }
        // He keeps the view he has. The next idea turns him when it is due, not the end of a run or a timer.
        float held = b.HasSteadyGaze ? MathF.Abs(GazeGate.Wrap(YawTo(pos, b.GazeAt) - pawn.EyeAngles.Y)) : 180f;
        bool lost = b.Gate.LostView(held, b.HeldBefore, now);
        b.HeldBefore = held;
        if (!b.HasSteadyGaze || Vector3.Distance(pos, b.GazeAt) < 120f || lost)
        {
            HoldView(st, b, pawn, pos, !b.HasSteadyGaze ? "hold_new" : held > GazeGate.FreeTurn ? "hold_" + b.LookReason.Replace("hold_", "") : "hold_near");
        }
        else if (speed < 40f && now >= b.NextWallAt) LeaveWall(st, b, pawn, pos, now);
        if (now > b.GazeUntil - 0.5f && Look(st, b, brain, EyeOf(pawn, pos), b.GazeAt, LookMedium, now)) b.GazeUntil = now + 1.8f;
    }

    // He stands and looks at a wall right in front of him: a little to the side there is often an open line.
    private void LeaveWall(BotRoundState st, BrainState b, CCSPlayerPawn pawn, Vector3 pos, float now)
    {
        var eye = EyeOf(pawn, pos);
        float yaw = GazeGate.Yaw(pos, b.GazeAt);
        b.NextWallAt = now + 1.5f;
        if (ViewRules.AwayFromWall(yaw, y => FreeAhead(eye, y, pawn)) is not { } open || !b.Gate.Allows(open - yaw, GazeCause.Path, now)) return;
        PointAt(st, b, pos, open, "hold_wall");
        b.HeldBefore = 180f; // the view is on its way there, not lost
        _wallFixed++;
    }

    private bool Walled(BrainState b, Expectation want, CCSPlayerPawn pawn, Vector3 eye, float now)
    {
        if (b.WalledId != want.Id || now >= b.NextWalledAt)
        {
            b.WalledId = want.Id;
            long fails = _traceFails;
            bool wall = FreeAhead(eye, GazeGate.Yaw(eye, want.Pos), pawn) < MathF.Min(ViewRules.WallNear, Vector3.Distance(eye, want.Pos) - 40f);
            b.NextWalledAt = now + (_traceFails > fails || NoTrace ? 0.1f : 0.15f); // not measured: ask again at once
            b.WalledUntil = wall ? now + 1f : 0f;
            if (wall) _wallAngles++;
        }
        return now < b.WalledUntil;
    }

    // Is the place he wants to watch really in sight from where he stands? Asked again after half a second or after a few steps.
    private bool ClearLine(BrainState b, KnownAngle angle, Vector3 eye, float now)
    {
        if (b.Lines.TryGetValue(angle.Id, out var known) && now < known.Until && now >= known.Until - 0.15f && MathF.Abs(known.From.Z - eye.Z) < 8f && Vector3.Distance(known.From, eye) < 48f && Vector3.Distance(known.At, angle.Pos) < 32f) return known.Clear;
        var head = angle.Pos with { Z = angle.Pos.Z + EyeHeight };
        if (b.Lines.Count > 128) b.Lines.Clear();
        float far = new System.Numerics.Vector2(head.X - eye.X, head.Y - eye.Y).Length();
        long fails = _traceFails;
        bool clear = far < 1f || ViewRules.ClearEnough(far, GazeGate.Yaw(eye, head), yaw => FreeTo(eye, yaw, far, head.Z));
        if (_traceFails > fails || NoTrace) return false; // not measured, so nothing to remember
        b.Lines[angle.Id] = (eye, angle.Pos, now + 0.15f, clear);
        if (!clear) _blockedLines++;
        return clear;
    }

    // Use the same geometry for learned angles and contacts.
    private float FreeTo(Vector3 eye, float yaw, float far, float z)
    {
        if (NoTrace) return 0f;
        float a = yaw * MathF.PI / 180f;
        try
        {
            float free = Trace.TraceEndShape(new Vector(eye.X, eye.Y, eye.Z), new Vector(eye.X + MathF.Cos(a) * far, eye.Y + MathF.Sin(a) * far, z), options: new TraceOptions { InteractsWith = SightMask }).Fraction * far;
            _traceErrors = 0;
            return free;
        }
        catch (Exception ex) { TraceFailed(ex); return 0f; }
    }

    private bool NoTrace => Server.CurrentTime < _traceAgainAt;

    // One failure can be a pawn that just left. If it goes on without a single success, the ray test pauses.
    private void TraceFailed(Exception ex)
    {
        _traceFails++;
        if (++_traceErrors < 20) return;
        _traceErrors = 0;
        _traceAgainAt = Server.CurrentTime + 10f;
        Log($"WARNING no ray test for 10 s, sight confirmation suspended: {ex.Message}");
    }

    // Distance to map geometry at eye height, up to 400 units. Only for the own view.
    private float FreeAhead(Vector3 eye, float yaw, CCSPlayerPawn pawn)
    {
        const float far = 400f;
        if (NoTrace) return 0f;
        float a = yaw * MathF.PI / 180f;
        try
        {
            var hit = Trace.TraceEndShape(new Vector(eye.X, eye.Y, eye.Z), new Vector(eye.X + MathF.Cos(a) * far, eye.Y + MathF.Sin(a) * far, eye.Z), pawn,
                new TraceOptions { InteractsWith = SightMask });
            _traceErrors = 0;
            return hit.Fraction * far;
        }
        catch (Exception ex)
        {
            TraceFailed(ex);
            return 0f;
        }
    }

    private static Vector3 EyeOf(CCSPlayerPawn pawn, Vector3 pos) => pos with { Z = pos.Z + pawn.ViewOffset.Z };

    // Every look of the brain goes through here: head height at the place he watches, with the error of his rank, never the floor.
    // ground = the place itself, b.GazeAt = the same with his error.
    private bool Look(BotRoundState st, BrainState b, CCSBot brain, Vector3 eye, Vector3 ground, int priority, float now)
    {
        b.LookPoint = ViewRules.Level(eye, ground, b.GazeAt with { Z = b.GazeAt.Z + EyeHeight }, st.Skills.EloOf(Skill.Crosshair));
        return NativeLook(brain, b.LookPoint, 1.8f, priority, now);
    }

    // Every tick. The game or another plugin drops the look or gives the game's own look-around free again, and a point he walks up to ends at his feet.
    // Waiting for the next thought was long enough to turn him around.
    private bool HoldRecentPeek(BotRoundState st, BrainState b, CCSPlayerController bot, CCSPlayerPawn pawn, CCSBot brain, Vector3 eye, float now)
    {
        if (!b.PeekPending || brain.IsEnemyVisible || b.Enemy < 0) return false;
        float age = now - b.LastSeenAt;
        bool interrupted = st.ViewToken != 0 || st.KnifeLocked || pawn.IsDefusing || pawn.BlindUntilTime > now
            || st.LastHurtAt > b.LastSeenAt || st.Hold is HoldKind.FakePlant or HoldKind.FakeDefuse
            || pawn.ActualMoveType == MoveType_t.MOVETYPE_LADDER || AimsAtCover(st.Slot, now)
            || HoldingGrenade(bot) || _nav.TryGetValue(st.Slot, out var nav) && nav.Mode == NavMode.Throw;
        bool enemyAlive = Utilities.GetPlayerFromSlot(b.Enemy) is { IsValid: true, PawnIsAlive: true };
        Vector3 holdTarget = b.LastPeek;
        bool clear = !interrupted && !ViewRules.AtHisFeet(eye, holdTarget) && CheckLine(pawn, eye, holdTarget) == LineStatus.Clear;
        // If the enemy ducked behind cover, derive and hold the nearest visible re-peek edge around that cover instead of flicking away or staring into the wall.
        if (!clear && !interrupted && enemyAlive && age is >= 0f and <= 1.15f && !NoTrace)
        {
            float far = new System.Numerics.Vector2(b.LastPeek.X - eye.X, b.LastPeek.Y - eye.Y).Length();
            if (ViewRules.DerivePeekCorner(eye, b.LastPeek, yaw => FreeTo(eye, yaw, MathF.Min(far + 60f, 1600f), b.LastPeek.Z)) is { } edge
                && !ViewRules.AtHisFeet(eye, edge))
            {
                holdTarget = edge;
                clear = true;
                _peekEdgeHolds++;
            }
        }
        if (!GazeGate.KeepPeek(age, enemyAlive, clear, interrupted))
        {
            b.PeekPending = false;
            return false;
        }
        const string owner = "recent-peek";
        if (!_arbiter.TryAcquire(st.Slot, BotResource.View, ArbPriority.Tactics, owner, 0.05f, now)) return false;
        if (!NativeLook(brain, holdTarget, 0.05f, LookMedium, now))
        {
            _arbiter.Release(st.Slot, BotResource.View, owner);
            return false;
        }
        b.HasSteadyGaze = false;
        b.GazeUntil = 0f;
        b.LookReason = owner;
        return true;
    }

    // Detects a teammate walking into the cone this bot is watching expecting an enemy:
    // immediately drops the redundant angle to pick an uncovered one, with a rare rank-scaled startle misfire.
    private bool CheckTeammateEnteredAngle(BotRoundState st, BrainState b, CCSPlayerController bot, CCSPlayerPawn pawn, Vector3 pos, Vector3 eye, float now)
    {
        if (now < _nextTeammateAngleCheck.GetValueOrDefault(st.Slot, 0f)) return false;
        _nextTeammateAngleCheck[st.Slot] = now + 0.35f;
        float watchYaw = pawn.EyeAngles.Y;
        bool expectingEnemy = b.Ready || b.LookReason is "fresh" or "urgent" or "noise" or "hit";
        foreach (var u in _cachedUnits)
        {
            if (u.IsCt != st.IsCt || u.Slot == st.Slot) continue;
            float dist = Vector3.Distance(pos, u.Pos);
            if (dist < 60f || dist > 900f) continue;
            float off = MathF.Abs(GazeGate.Wrap(GazeGate.Yaw(pos, u.Pos) - watchYaw));
            if (off > 24f) continue;
            if (CheckLine(pawn, eye, u.Pos with { Z = u.Pos.Z + EyeHeight }) != LineStatus.Clear) continue;
            var eval = TeamClearMemory.EvaluateTeammateEntry(off, dist, expectingEnemy, st.Skills[Skill.Composure], _rng.NextSingle());
            if (!eval.DropAngle) continue;
            if (eval.StartleShot && _api != null && ActiveWeapon(bot) is { } gun && IsKnownWeapon(gun) && !st.KnifeLocked)
            {
                // Single brief startled tap on delayed friend-or-foe ID (never sustained intentional TK).
                try { _api.InjectUsercmd(st.Slot, InAttack, RealMs(0.05f)); _startleShots++; }
                catch (Exception ex) { WarnApi("InjectUsercmd/Startle", st.Slot, ex); }
            }
            // Drop this angle immediately so the bot switches to an uncovered angle on next mind selection.
            b.GazeId = -1;
            b.HasSteadyGaze = false;
            b.GazeUntil = 0f;
            b.NextThinkAt = now + 0.05f;
            return false;
        }
        return false;
    }

    private void GuardView(BotRoundState st, BrainState b, CCSPlayerController bot, CCSPlayerPawn pawn, CCSBot brain, Vector3 pos, Vector3 eye, float now)
    {
        if (_lookOffset <= 0 || brain.IsEnemyVisible || AimsAtCover(st.Slot, now)) return;
        if (brain.IsStuck && pawn.AbsVelocity.Length2D() < 70f)
        {
            float yaw = GazeGate.StuckYaw(pawn.EyeAngles.Y, pawn.EyeAngles.Y);
            PointAt(st, b, pos, yaw, "hold_stuck");
            if (TryReadLook(brain, out int stuckState, out _)) if (stuckState != 0) ClearGameLook(brain);
            if (Look(st, b, brain, eye, b.GazeAt, LookMedium, now)) b.GazeUntil = now + 1.8f;
            return;
        }
        if (brain.InhibitLookAroundTimestamp < now + 0.5f) brain.InhibitLookAroundTimestamp = now + 1f;
        if (!b.HasSteadyGaze || st.ViewToken != 0 || now - st.LastShotAt < 0.6f || now - st.LastHurtAt < 0.6f || pawn.IsDefusing || pawn.BlindUntilTime > now
            || pawn.ActualMoveType == MoveType_t.MOVETYPE_LADDER || HoldingGrenade(bot)
            || _nav.TryGetValue(st.Slot, out var nav) && nav.Mode == NavMode.Throw && nav.Holding) return;
        if (!TryReadLook(brain, out int state, out int prio) || prio > LookHigh) return;
        var spot = brain.LookAtSpot;
        var at = state == 0 ? b.LookPoint : new Vector3(spot.X, spot.Y, spot.Z);
        if (ViewRules.AtHisFeet(eye, at))
        {
            HoldView(st, b, pawn, pos, "hold_feet");
            _floorLooks++;
            if (state != 0) ClearGameLook(brain);
        }
        else if (state != 0) return;
        if (Look(st, b, brain, eye, b.GazeAt, LookMedium, now)) b.GazeUntil = now + 1.8f;
    }

    private static void HoldView(BotRoundState st, BrainState b, CCSPlayerPawn pawn, Vector3 pos, string why)
    {
        float yaw = GazeGate.Settle(pawn.EyeAngles.Y, b.YawCount > 1 ? GazeGate.Wrap(b.Yaws[0] - b.Yaws[1]) : 0f) * MathF.PI / 180f;
        // Standing at a wall he looks along the open line next to it. On the run the way decides.
        if (!b.Running) yaw = ViewRules.OpenYaw(pos, yaw * 180f / MathF.PI, b.Open) * MathF.PI / 180f;
        PointAt(st, b, pos, yaw * 180f / MathF.PI, why);
        b.NextWallAt = 0f;
    }

    private static void PointAt(BotRoundState st, BrainState b, Vector3 pos, float degrees, string why)
    {
        float yaw = degrees * MathF.PI / 180f;
        float drop = SkillRules.Mix(16f, 0f, st.Skills[Skill.Crosshair]);
        b.GazeAt = new Vector3(pos.X + MathF.Cos(yaw) * 420f, pos.Y + MathF.Sin(yaw) * 420f, pos.Z - drop);
        b.HasSteadyGaze = true;
        b.LookReason = why;
        b.GazeUntil = 0f;
    }

    private void LookAlongPath(BotRoundState st, BrainState b, CCSPlayerPawn pawn, CCSBot brain, Vector3 pos, float now)
    {
        if (brain.IsStuck && pawn.AbsVelocity.Length2D() < 70f)
        {
            float yaw = GazeGate.StuckYaw(pawn.EyeAngles.Y, pawn.EyeAngles.Y);
            PointAt(st, b, pos, yaw, "hold_stuck");
            if (Look(st, b, brain, EyeOf(pawn, pos), b.GazeAt, LookMedium, now)) b.GazeUntil = now + 1.8f;
            return;
        }
        var way = b.Trail.Direction;
        var eye = EyeOf(pawn, pos);
        float speed = pawn.AbsVelocity.Length2D();
        float back = MathF.Abs(GazeGate.Wrap(MathF.Atan2(way.Y, way.X) * 180f / MathF.PI - pawn.EyeAngles.Y));
        // Never walk back-first into an uncleared room: when moving forward into a cell that is not trusted-clear,
        // release stale rearward gaze and face forward to clear the room/next visible corner.
        var aheadPos = pos + new Vector3(way.X * 160f, way.Y * 160f, 0f);
        bool enteringUncleared = speed >= 90f && !_clearMem.IsTrustedClear(st.IsCt, st.Slot, aheadPos, now, st.Rank.Elo, trustRoll: 0.35f);
        bool gazeBlocked = b.HasSteadyGaze && !NoTrace && FreeAhead(eye, GazeGate.Yaw(pos, b.GazeAt), pawn) < MathF.Min(180f, Vector3.Distance(pos, b.GazeAt) - 32f);
        // Slowing down at the end of a run, or some steps backwards or sideways while watching a clear angle: keep view.
        if (speed < 70f || !enteringUncleared && !gazeBlocked && back > 75f && (!b.Trail.Steady || !b.Gate.Allows(back, GazeCause.Path, now, b.Trail.Straight)))
        {
            if (!b.HasSteadyGaze || Vector3.Distance(pos, b.GazeAt) < 120f || gazeBlocked) HoldView(st, b, pawn, pos, "hold_run");
            if (now > b.GazeUntil - 0.5f && Look(st, b, brain, eye, b.GazeAt, LookMedium, now)) b.GazeUntil = now + 1.8f;
            return;
        }
        // Somebody may stand behind the corner he comes to: the crosshair waits at its edge.
        bool corner = false;
        if (CornerLook(st, pos, eye, way, now) is { } edge && MathF.Abs(GazeGate.Wrap(edge - MathF.Atan2(way.Y, way.X) * 180f / MathF.PI)) < 75f
            && (enteringUncleared || gazeBlocked || b.Gate.Allows(GazeGate.Wrap(edge - pawn.EyeAngles.Y), GazeCause.Path, now, b.Trail.Straight)))
        {
            (corner, way) = (true, new System.Numerics.Vector2(MathF.Cos(edge * MathF.PI / 180f), MathF.Sin(edge * MathF.PI / 180f)));
        }
        var target = new Vector3(pos.X + way.X * 460f, pos.Y + way.Y * 460f, pos.Z - SkillRules.Mix(14f, 0f, st.Skills[Skill.Crosshair]));
        b.Gate.Turned(GazeGate.Wrap(YawTo(pos, target) - pawn.EyeAngles.Y), GazeCause.Path, now, _rng);
        b.GazeAt = target;
        b.HasSteadyGaze = true;
        b.GazeId = -1;
        b.LookReason = corner ? "corner" : "path";
        if (Look(st, b, brain, eye, target with { Z = pos.Z }, LookMedium, now)) b.GazeUntil = now + 1.8f;
    }

    // Shared bounds-checked reader for the native look state/priority adjacent to m_lookAtSpot.
    private unsafe bool TryReadLook(CCSBot brain, out int state, out int prio)
    {
        state = prio = 0;
        if (_lookOffset <= 0 || brain.Handle == 0) return false;
        state = *(int*)(brain.Handle + _lookOffset - 4);
        prio = *(int*)(brain.Handle + _lookOffset + 12);
        if (state is < 0 or > 2 || prio is < 0 or > 3)
        {
            _lookOffset = -2;
            Log($"WARNING unexpected look state {state}/{prio}: bots do not watch expected angles");
            state = prio = 0;
            return false;
        }
        return true;
    }

    // Where the game itself lets him look, if it is not what the brain ordered. The highest priority always stays with the game.
    private Vector3? GameLooksAt(BrainState b, CCSBot brain, out int prio)
    {
        if (!TryReadLook(brain, out int state, out prio) || state == 0 || prio > LookHigh) return null;
        var at = new Vector3(brain.LookAtSpot.X, brain.LookAtSpot.Y, brain.LookAtSpot.Z);
        return Vector3.Distance(at, b.LookPoint) > 30f ? at : null;
    }

    private unsafe void ClearGameLook(CCSBot brain)
    {
        if (TryReadLook(brain, out _, out _)) *(int*)(brain.Handle + _lookOffset - 4) = 0;
    }

    private bool LookEnded(CCSBot brain) => TryReadLook(brain, out int state, out _) && state == 0;

    // Counts who is behind the far turns: the fight, the game itself, or one of the reasons of the brain.
    private readonly Dictionary<string, int> _turnsBy = new();
    private int _stillSamples, _stillTurns;

    private void NoteTurn(BotRoundState st, BrainState b, CCSPlayerPawn pawn, CCSBot brain, float now)
    {
        if (now < b.NextYawAt) return;
        b.NextYawAt = now + 0.12f;
        for (int i = b.Yaws.Length - 1; i > 0; i--) b.Yaws[i] = b.Yaws[i - 1];
        b.Yaws[0] = pawn.EyeAngles.Y;
        if (++b.YawCount < b.Yaws.Length || pawn.AbsVelocity.Length2D() >= 40f) return;
        _stillSamples++;
        float sum = 0f;
        for (int i = 1; i < b.Yaws.Length; i++) sum += MathF.Abs(GazeGate.Wrap(b.Yaws[i - 1] - b.Yaws[i]));
        if (sum <= 60f) return;
        _stillTurns++;
        string who = b.LookReason;
        if (brain.IsEnemyVisible) who = "enemy";
        else if (now - st.LastShotAt < 0.6f || now - st.LastHurtAt < 0.9f || now - b.LastSeenAt < 1.2f) who = "fight";
        else if (_nav.TryGetValue(st.Slot, out var nav) && nav.Mode == NavMode.Throw && nav.Holding) who = "throw";
        else if (st.ViewToken != 0) who = "lock";
        else if (brain.Enemy.Value is { IsValid: true, Health: > 0 }) who = "chase_" + b.LookReason; // the game still hunts somebody
        else if (TryReadLook(brain, out int state, out int prio))
        {
            var at = brain.LookAtSpot;
            if (state == 0) who = "free_" + b.LookReason;
            else if (brain.EyeAnglesUnderPathFinderControl) who = "pathfinder";
            else if (Vector3.Distance(new Vector3(at.X, at.Y, at.Z), b.LookPoint) > 30f) who = "game" + prio;
        }
        _turnsBy[who] = _turnsBy.GetValueOrDefault(who) + 1;
    }

    // Everything that speaks for an angle: who he knows about, what is common here, what these opponents did before.
    private List<Expectation> BuildMind(BotRoundState st, BotIdentity id, BrainState b, Vector3 pos, Vector3 eye, float now)
    {
        float sense = st.Skills[Skill.GameSense];
        long startedMind = System.Diagnostics.Stopwatch.GetTimestamp();
        var angles = Angles.From(pos, st.IsCt);
        b.Open = angles;
        var known = angles.Where(a => Anticipation.KnowsAngle(a.Id, id.Seed, a.Share, sense)).ToList();
        var all = new List<Expectation>();
        bool clear(KnownAngle a) => ClearLine(b, a, eye, now);

        foreach (var k in _know.KnownTo(st.Slot, st.IsCt, now))
        {
            float age = MathF.Max(0f, now - k.Belief.At);
            var at = k.Belief.Pos;
            if (Vector3.Distance(at, pos) > 2800f || k.FirstHand && k.Belief.Seen && NotYetNoticed(st, b, k, now)) continue;
            float w = Anticipation.BeliefWeight(age, k.FirstHand, sense);
            // Just out of his own sight: he comes back where he went. Later, or if only a mate saw him, he may come through any opening nearby.
            // The dot on the radar itself is behind a wall. Nobody aims at that. FirstHand and Seen can come from two different people, so ask for his own eyes.
            var mine = _know.Own(st.Slot, k.Enemy);
            float lostFor = mine is { } m ? now - m.SeenAt : 99f;
            // Ways on foot count, not the distance through the wall: an angle he cannot have reached yet is no reason to look there.
            // As long as somebody sees him there is nothing to predict.
            var field = age > 0.25f && NavGraph.Horizon(st.Rank.Elo) > 0f ? FieldFrom(k.Enemy, at) : null;
            bool reached(KnownAngle a) => (field == null || _predictionNav!.Reaches(field, a.Pos, age)) && clear(a);
            var line = ViewRules.Sightline(pos, at, age, lostFor < TeamKnowledge.Memory ? mine!.Value.SeenPos : null, lostFor, heard: mine is { Seen: false } own && own.At >= k.Belief.At, known, reached);
            bool ran = b.LastTrack.Enemy == k.Enemy && lostFor > 0.1f;
            if (ran && PredictedExit(st.Slot, b.LastTrack, now, st.Rank.Elo) is { } portal) line = portal;
            // He is around the corner by now, or only a mate saw him: the next corner he can come out of.
            else if (field != null && (line == null || ran && lostFor > 0.5f) &&
                NextExit(field, pos, ran && lostFor <= age + 0.1f ? b.LastTrack.Velocity : default, age, st.Rank.Elo, clear) is { } next) line = next;
            if (line != null && !clear(new KnownAngle(line.Value, w, 1_000_000 + k.Enemy))) line = null;
            if (line == null) _wallLooks++;
            all.Add(new Expectation(line ?? at, w, Fresh: true, 1_000_000 + k.Enemy, Urgent: lostFor < 1.2f, Blind: line == null));
        }
        foreach (var t in _threats)
        {
            if (t.OnlySlot != st.Slot || t.ByCt == st.IsCt || now < t.At || now - t.At > ThreatMemory) continue;
            // Where a mate fell is not where the enemy stands. He watches the way from there to him, not the body.
            bool fell = t.Weight == DeathWeight;
            var field = fell && now > t.At && NavGraph.Horizon(st.Rank.Elo) > 0f ? FieldFrom(t.SourceSlot, t.Pos) : null;
            var line = ViewRules.Sightline(pos, t.Pos, now - t.At, null, 99f, heard: !fell, known, a => (field == null || _predictionNav!.Reaches(field, a.Pos, now - t.At)) && clear(a))
                ?? (field == null ? null : NextExit(field, pos, default, now - t.At, st.Rank.Elo, clear));
            if (line != null && !clear(new KnownAngle(line.Value, t.Weight, 2_000_000 + t.SourceSlot))) line = null;
            all.Add(new Expectation(line ?? t.Pos, MathF.Min(1f, t.Weight) * 0.8f * (1f - (now - t.At) / ThreatMemory), Fresh: true, 2_000_000 + t.SourceSlot,
                Urgent: line != null && now - t.At < 1f && Vector3.Distance(t.Pos, pos) < 1200f, Blind: line == null));
        }
        // Where the last steps or shots came from. He knows the direction and what he saw there, nothing about the enemy himself.
        if (b.Heard is { } heard)
        {
            float w = heard.WeightAt(now);
            if (w <= 0f) b.Heard = null;
            else if (Vector3.Distance(heard.Point, pos) > 140f && clear(new KnownAngle(heard.Point, w, HeardId)))
                all.Add(new Expectation(heard.Point, w, Fresh: true, HeardId, Urgent: heard.Hit && now - heard.At < 1.2f));
        }
        var news = all.ToList();
        foreach (var a in known)
            if (!Anticipation.HiddenWith(news, a, clear)) all.Add(new Expectation(a.Pos, MathF.Min(0.9f, a.Share * 0.9f + 0.5f * id.Reads.Expects(a.Pos)), Fresh: false, a.Id));
        // The angles of his post are habits too: next to an enemy behind a wall they need an open line.
        int habits = all.Count;
        AddPostAngles(st.Slot, pos, all);
        for (int i = all.Count - 1; i >= habits; i--)
            if (Anticipation.HiddenWith(news, new KnownAngle(all[i].Pos, all[i].Weight, all[i].Id), clear)) all.RemoveAt(i);
        var picked = Anticipation.Pick(all, sense);
        _mindTime.Add(startedMind);
        return picked;
    }

    // The team knowledge has an enemy as soon as he is on the screen. The bot himself needs his reaction time first.
    private static bool NotYetNoticed(BotRoundState st, BrainState b, Known k, float now)
    {
        float at = k.Belief.SeenAt;
        var s = b.Sighted.GetValueOrDefault(k.Enemy, (First: at, Last: -99f));
        b.Sighted[k.Enemy] = s = at - s.Last > 3f ? (at, at) : (s.First, MathF.Max(s.Last, at));
        return now - s.First < st.BaseReact && now - b.Met.GetValueOrDefault(k.Enemy, -99f) > 3f;
    }

    // ==================================================================
    // The game's own look-at spot
    // ==================================================================

    // Layout of CCSBot around m_lookAtSpot, checked with the live game (December 2026): the state is the int before it, the priority
    // the int behind it. Both are missing in the schema. The engine turns with the spring of the bot's profile, so there is no snap.
    private unsafe bool NativeLook(CCSBot brain, Vector3 at, float seconds, int priority, float now)
    {
        if (_lookOffset == -1)
        {
            int spot = Schema.GetSchemaOffset("CCSBot", "m_lookAtSpot"), duration = Schema.GetSchemaOffset("CCSBot", "m_lookAtSpotDuration"),
                inhibit = Schema.GetSchemaOffset("CCSBot", "m_inhibitLookAroundTimestamp");
            _lookOffset = spot > 0 && duration - spot == 16 && spot - inhibit == 8 ? spot : -2;
            if (_lookOffset < 0) Log("WARNING unknown bot layout in this CS2 build: bots do not watch expected angles");
        }
        if (_lookOffset < 0 || brain.Handle == 0) return false;
        int* state = (int*)(brain.Handle + _lookOffset - 4), prio = (int*)(brain.Handle + _lookOffset + 12);
        if (*state is < 0 or > 2 || *prio is < 0 or > 3)
        {
            _lookOffset = -2;
            Log($"WARNING unexpected look state {*state}/{*prio}: bots do not watch expected angles");
            return false;
        }
        // The game looks at something more important, e.g. a grenade or a noise.
        if (*state != 0 && *prio > priority && brain.LookAtSpotTimestamp + brain.LookAtSpotDuration > now) return false;
        brain.LookAtSpot.X = at.X;
        brain.LookAtSpot.Y = at.Y;
        brain.LookAtSpot.Z = at.Z;
        brain.LookAtSpotDuration = seconds;
        brain.LookAtSpotTimestamp = now;
        brain.LookAtSpotAngleTolerance = 5f;
        brain.LookAtSpotClearIfClose = false;
        brain.LookAtSpotAttack = false;
        brain.InhibitLookAroundTimestamp = now + MathF.Max(seconds, 2.2f);
        *prio = priority;
        *state = 1;
        return true;
    }

    // ==================================================================
    // Mind games: burnt places, unusual places, quiet steps
    // ==================================================================

    // Somebody was there a moment ago and does not know where he is: no reason to make noise.
    private void ConsiderQuietWalk(BotRoundState st, BrainState b, float dist, float speed, float sense, float now)
    {
        if (now < b.NextWalkAt || speed < 150f || dist is < 220f or > 1100f || _bombPlanted && st.IsCt || RoundTimeLeft(now) < 30f) return;
        b.NextWalkAt = now + 3f;
        if (_nav.TryGetValue(st.Slot, out var nav) && nav.Mode == NavMode.Go) return; // in an execute speed counts more
        if (_rng.NextDouble() >= sense * 0.6f) return;
        try
        {
            st.QuietWalkId = _api!.InjectUsercmd(st.Slot, InSpeed, RealMs(Between(1.2, 2.4)));
            if (st.QuietWalkId > 0) _quietWalks++;
        }
        catch (Exception ex) { WarnApi("InjectUsercmd", st.Slot, ex); }
    }

    private void StopQuietWalk(BotRoundState st)
    {
        long id = st.QuietWalkId;
        st.QuietWalkId = -1;
        if (id <= 0 || _api == null) return;
        try { _api.CancelUsercmdInjection(st.Slot, id); }
        catch (Exception ex) { WarnApi("CancelUsercmdInjection", st.Slot, ex); }
    }

    // He stands where these opponents met him before, and nobody has come yet.
    private void ConsiderBurntPlace(BotRoundState st, BotIdentity id, BrainState b, CCSPlayerController bot, Vector3 pos, float speed, Vector3 watched, float now)
    {
        if (speed > 60f) { b.SettledAt = now; b.CheckedPlace = false; return; }
        if (b.CheckedPlace || now - b.SettledAt < 2.5f) return;
        b.CheckedPlace = true;
        float burnt = id.Reads.Burnt(pos);
        if (burnt < 0.3f || _rng.NextDouble() >= st.Skills[Skill.Positioning] * burnt) return;
        Relocate(st, id, b, bot, pos, watched, now);
    }

    private void ConsiderLeaving(BotRoundState st, BotIdentity id, BrainState b, CCSPlayerController bot, Vector3 target, bool killed, float now)
    {
        if (now < b.NextLeaveAt || PositionOf(bot) is not { } pos) return;
        b.NextLeaveAt = now + 6f;
        if (_rng.NextDouble() < Anticipation.LeaveChance(st.Skills[Skill.Positioning], id.Reads.Burnt(pos), killed)) Relocate(st, id, b, bot, pos, target, now);
    }

    // A place that watches the same area, where somebody already stood, and best one where nobody looks first.
    private void Relocate(BotRoundState st, BotIdentity id, BrainState b, CCSPlayerController bot, Vector3 pos, Vector3 target, float now)
    {
        // After the plant the bomb decides where everybody has to be, and an order of a human player always counts.
        if (!HasNav || _bombPlanted || now < st.OrderUntil || CarriesBomb(bot) || st.Hold != HoldKind.None || RoundTimeLeft(now) < 20f) return;
        BotNavState? before = null;
        if (_nav.TryGetValue(st.Slot, out var nav))
        {
            if (nav.Mode is NavMode.Go or NavMode.Stage or NavMode.Throw) return; // the plan of the team comes first
            before = nav.Mode switch { NavMode.Tether or NavMode.Post => nav, NavMode.Spot => nav.After, _ => null };
        }
        float skill = st.Skills[Skill.Positioning];
        var pawn = bot.PlayerPawn.Value;
        float CoverScore(Vector3 spot)
        {
            if (NoTrace || pawn is not { IsValid: true }) return 1f;
            var spotEye = spot with { Z = spot.Z + EyeHeight };
            var targetHead = target with { Z = target.Z + EyeHeight };
            bool sightClear = CheckLine(pawn, spotEye, targetHead) == LineStatus.Clear;
            if (!sightClear) return 0f; // never move behind a wall where the watched angle is occluded
            float yaw = GazeGate.Yaw(spot, target);
            float nearestCover = MathF.Min(
                MathF.Min(FreeBody(spot, yaw + 90f, 260f, pawn), FreeBody(spot, yaw - 90f, 260f, pawn)),
                FreeBody(spot, yaw + 180f, 260f, pawn));
            return ViewRules.HoldCoverBonus(sightClear, nearestCover);
        }
        var best = Angles.Watching(target, st.IsCt, pos, 150f, 850f)
            .Select(c => (Cell: c, Score: Anticipation.PlaceScore(Angles.Usual(c.Pos, st.IsCt), id.Reads.Burnt(c.Pos), Vector3.Distance(c.Pos, pos), skill) * CoverScore(c.Pos) * Between(0.75, 1.25)))
            .OrderByDescending(c => c.Score).FirstOrDefault();
        if (best.Cell == null || best.Score < 0.2f) return;
        if (nav is { Issued: true }) Release(st.Slot, nav);
        _nav[st.Slot] = new BotNavState
        {
            Mode = NavMode.Spot, Goal = best.Cell.Pos, StopAt = 90f, Route = 2, ProgressAt = now, DelayUntil = now + Between(0.3, 0.9),
            Until = now + Between(9, 16), After = before
        };
        b.CheckedPlace = true;
        b.NextLeaveAt = now + 8f;
        _relocations++;
        if (_brainLog) Log(FormattableString.Invariant($"relocate slot={st.Slot} rank={st.Rank.Id} dist={Vector3.Distance(pos, best.Cell.Pos):0} score={best.Score:0.00}"));
    }

    // ==================================================================
    // Learning and numbers
    // ==================================================================

    private void NoteBrainShot(CCSPlayerController? p)
    {
        if (p is not { IsValid: true, IsBot: true } || !_brains.TryGetValue(p.Slot, out var b) || !_round.TryGetValue(p.Slot, out var st)) return;
        float now = Server.CurrentTime;
        TrackBlockedGlass(st, b, p, now);
        if (b.Shot || b.Enemy < 0) return;
        b.Shot = true;
        float t = now - b.ContactAt;
        if (t is < 0f or > 2.5f) return;
        if (b.Watched)
        {
            Log(FormattableString.Invariant($"firstshot slot={p.Slot} rank={st.Rank.Id} kind=Off t={t:0.000}"));
            return;
        }
        var key = (st.Tier, b.Kind);
        if (!_shotTimes.TryGetValue(key, out var list)) _shotTimes[key] = list = new();
        list.Add(t);
        if (_brainLog) Log(FormattableString.Invariant($"firstshot slot={p.Slot} rank={st.Rank.Id} kind={b.Kind} t={t:0.000}"));
    }

    // Any hit resets the blocked-shot counter for this shooter.
    private void NoteBrainHurt(CCSPlayerController? attacker, CCSPlayerController? victim)
    {
        if (attacker is not { IsValid: true, IsBot: true } || victim is not { IsValid: true } || attacker.Team == victim.Team) return;
        if (!_brains.TryGetValue(attacker.Slot, out var b)) return;
        b.GlassDryShots = 0;
        b.GlassLastHitAt = Server.CurrentTime;
    }

    // Detects bots staring through solid non-penetrable glass (e.g. glass elevator) and firing repeatedly with 0 damage.
    // Strict criteria prevent false positives in normal gunfights: BrainOn only, stationary (<45 u/s), tight aim (<4.5 deg),
    // >=6 consecutive 0-damage shots spanning >=0.55s with no hit in the last 1.5s.
    private void TrackBlockedGlass(BotRoundState st, BrainState b, CCSPlayerController bot, float now)
    {
        if (b.Watched || this.IsObjectiveBusy(st.Slot) || !BrainOn(st) || _api == null || now - b.GlassLastHitAt < 1.5f) return;
        if (bot.PlayerPawn.Value is not { IsValid: true, Bot: { IsEnemyVisible: true } brain } pawn
            || brain.Enemy.Value is not { IsValid: true, AbsOrigin: { } eo } enemyPawn
            || enemyPawn.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } enemy
            || PositionOf(bot) is not { } pos) return;

        if (pawn.AbsVelocity.Length2D() > 45f || !ConfirmedSight(bot, enemy)) return; // moving spray is not a stationary glass stalemate
        var enemyPos = new Vector3(eo.X, eo.Y, eo.Z);
        var eye = pos with { Z = pos.Z + pawn.ViewOffset.Z };
        var aimAt = enemyPos with { Z = enemyPos.Z + EyeHeight };
        if (Vector3.Distance(eye, aimAt) > 1400f || GazeError(pawn, eye, aimAt) > 4.5f) return;

        if (b.GlassEnemy != enemy.Slot || now - b.GlassFirstShotAt > 2.2f)
        {
            b.GlassEnemy = enemy.Slot;
            b.GlassDryShots = 1;
            b.GlassFirstShotAt = now;
            return;
        }
        if (++b.GlassDryShots < 6 || now - b.GlassFirstShotAt < 0.55f) return;

        b.GlassDryShots = 0;
        _glassAborts++;
        try { _api.SuppressUsercmd(st.Slot, InAttack, RealMs(0.65f)); }
        catch (Exception ex) { WarnApi("SuppressUsercmd/Glass", st.Slot, ex); }
        if (_identities.TryGetValue(st.Slot, out var id))
            Relocate(st, id, b, bot, pos, enemyPos, now);
        if (_brainLog) Log($"glass_blocked slot={st.Slot} enemy={enemy.Slot} dist={(int)Vector3.Distance(eye, aimAt)}");
    }

    private void NoteBrainDeath(CCSPlayerController? victim, CCSPlayerController? killer, bool headshot)
    {
        if (_round.Count == 0 || victim is not { IsValid: true } || killer is not { IsValid: true } || victim.Team == killer.Team) return;
        if (_brainLog && _identities.TryGetValue(killer.Slot, out var ki)) Log($"kill slot={killer.Slot} victim={victim.Slot} brain={(BrainOn(ki) ? 1 : 0)} hs={(headshot ? 1 : 0)} side={(killer.Team == CsTeam.CounterTerrorist ? "CT" : "T")}");
        float now = Server.CurrentTime;
        if (_identities.TryGetValue(victim.Slot, out var dead) && _round.TryGetValue(victim.Slot, out var ds) && BrainOn(dead))
        {
            float rate = SkillRules.Mix(0.25f, 1f, ds.Skills[Skill.Learning]);
            if (_know.Own(victim.Slot, killer.Slot) is { Seen: true } last && now - last.SeenAt < 1.5f)
                dead.Reads.Met(last.SeenPos, rate, diedToIt: true);
            if (PositionOf(victim) is { } at) dead.Reads.Burn(at, 0.6f * rate);
        }
        if (_identities.TryGetValue(killer.Slot, out var id) && _round.TryGetValue(killer.Slot, out var st) && BrainOn(id)
            && !this.IsObjectiveBusy(killer.Slot) && killer.PawnIsAlive && PositionOf(killer) is { } own
            && _brains.TryGetValue(killer.Slot, out var killerBrain) && killerBrain.Enemy == victim.Slot && now - killerBrain.LastSeenAt < 0.5f)
        {
            id.Reads.Burn(own, 0.4f);
            ConsiderLeaving(st, id, killerBrain, killer, killerBrain.ContactPos, killed: true, now);
        }
    }

    private void NoteBrainRoundEnd(int winner)
    {
        if (_brainLog) Log($"roundwin side={(winner == (int)CsTeam.CounterTerrorist ? "CT" : "T")}");
    }

    private void LogBrainStats()
    {
        if (_stillSamples > 0)
            Log(FormattableString.Invariant($"brain turns: still_samples={_stillSamples} still_spin={100.0 * _stillTurns / _stillSamples:0.0}% {string.Join(' ', _turnsBy.OrderByDescending(k => k.Value).Select(k => $"{k.Key}={k.Value}"))}"));
        Log($"brain view: floor_fixed={_floorLooks} behind_wall={_wallLooks} air_mode={_airMode.ToString().ToLowerInvariant()} air_back={_airBack} air_other={_airOther} air_knocks={_airKnocks} air_turns={_airTurns} air_kept={_airKept} wall_fixed={_wallFixed} wall_angles={_wallAngles} blocked_lines={_blockedLines}");
        Log($"brain jumps: made={_jumpsMade} standing={_jumpsStanding} nowhere={_jumpsNowhere} unstuck_steps={_unstuckSteps} unstuck_ways={_unstuckWays}");
        Log($"brain sounds: looks={_soundLooks} kept={_soundKept} lost={_soundLost} exits_predicted={_emerges}");
        Log($"brain corners: mode={_cornerMode.ToString().ToLowerInvariant()} seen={_cornersSeen} cares={_cornerLooks} wide={_cornersWide} ticks={_cornerTicks} blocked={_cornerBlocked} looks={string.Join('/', _cornerWhy)}");
        int n = _contactKinds.Sum();
        if (n == 0) return;
        Log($"brain stats: contacts={n} expected={_contactKinds[0]} known={_contactKinds[1]} surprise={_contactKinds[2]} gazes={_gazes} relocations={_relocations} quiet_walks={_quietWalks} glass_aborts={_glassAborts} peek_edges={_peekEdgeHolds} sector_splits={_sectorSplits} startles={_startleShots} places={_angles?.Cells ?? 0}");
        foreach (var ((tier, kind), list) in _shotTimes.OrderBy(k => k.Key.Tier).ThenBy(k => k.Key.Kind))
        {
            var sorted = list.Order().ToList();
            Log(FormattableString.Invariant($"brain first shot: tier={tier.ToString().ToLowerInvariant()} kind={kind.ToString().ToLowerInvariant()} n={sorted.Count} median={sorted[sorted.Count / 2]:0.000}"));
        }
    }

    [ConsoleCommand("humanbots_brain", "Expected angles, surprise and skill profiles: humanbots_brain on|off|start_t|start_ct (one team only, for comparisons)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdBrain(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount >= 2)
        {
            BrainMode? mode = cmd.GetArg(1).Trim().ToLowerInvariant() switch
            {
                "on" or "1" => BrainMode.On,
                "off" or "0" => BrainMode.Off,
                "start_t" => BrainMode.StartT,
                "start_ct" => BrainMode.StartCt,
                _ => null
            };
            if (mode is not { } m) { Answer(cmd, "Usage: humanbots_brain on|off|start_t|start_ct"); return; }
            _brainMode = m;
            foreach (var (slot, st) in _round)
            {
                if (BrainOn(st) || !_brains.Remove(slot)) continue;
                _corners.Remove(slot);
                StopQuietWalk(st);
                if (_nav.TryGetValue(slot, out var nav) && nav.Mode == NavMode.Spot) LeaveSpot(slot, nav, Server.CurrentTime);
                RefreshProfile(st, "brain off");
            }
        }
        Answer(cmd, $"[HumanBots] brain={_brainMode.ToString().ToLowerInvariant()} (skill profiles change at the next round)");
    }

    [ConsoleCommand("humanbots_brain_log", "Log every contact, first shot and relocation: humanbots_brain_log 0|1")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdBrainLog(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount >= 2) _brainLog = cmd.GetArg(1).Trim() is "1" or "on";
        Answer(cmd, $"[HumanBots] brain_log={(_brainLog ? 1 : 0)}");
    }

    [ConsoleCommand("humanbots_skills", "Show the strong and weak sides of every bot (0 to 100)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdSkills(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        foreach (var (slot, id) in _identities.OrderBy(i => i.Key))
        {
            var s = SkillsOf(id);
            Answer(cmd, string.Create(CultureInfo.InvariantCulture, $"[{slot}] {id.PlayerName} {RankOf(id).Id} {id.Role} total={(int)MathF.Round(s.Total * 100)} {s.Describe()}"));
        }
    }
}
