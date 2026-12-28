using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Cvars.Validators;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Every bot hears for itself, as well as its rank allows. Only the server console can change the cvars.
public sealed partial class HumanBotsPlugin
{
    public FakeConVar<int> HearLowStep = HearCvar("low_step", "footstep range, low ranks", HearingRules.LowStep);
    public FakeConVar<int> HearLowGun = HearCvar("low_gun", "gunfire alert range, low ranks (never a position)", HearingRules.LowGun);
    public FakeConVar<int> HearLowError = HearCvar("low_error", "position error after a hit by an unseen enemy, low ranks", HearingRules.LowError);
    public FakeConVar<int> HearMidStep = HearCvar("mid_step", "footstep range, mid ranks", HearingRules.MidStep);
    public FakeConVar<int> HearMidGun = HearCvar("mid_gun", "gunfire range, mid ranks", HearingRules.MidGun);
    public FakeConVar<int> HearMidError = HearCvar("mid_error", "position error, mid ranks", HearingRules.MidError);
    public FakeConVar<int> HearHighStep = HearCvar("high_step", "footstep range, high ranks", HearingRules.HighStep);
    public FakeConVar<int> HearHighGun = HearCvar("high_gun", "gunfire range, high ranks", HearingRules.HighGun);
    public FakeConVar<int> HearHighError = HearCvar("high_error", "position error, high ranks", HearingRules.HighError);
    public FakeConVar<int> HearProStep = HearCvar("pro_step", "footstep range, p25k, LEM, Global and pro", HearingRules.ProStep);
    public FakeConVar<int> HearProGun = HearCvar("pro_gun", "gunfire range, p25k, LEM, Global and pro", HearingRules.ProGun);
    public FakeConVar<int> HearProError = HearCvar("pro_error", "position error, p25k, LEM, Global and pro", HearingRules.ProError);

    private static FakeConVar<int> HearCvar(string name, string text, int value) =>
        new($"humanbots_hear_{name}", $"Bot hearing: {text}", value, ConVarFlags.FCVAR_NONE, new RangeValidator<int>(0, 5000));

    private HearingProfile HearingOf(RankSpec rank) => HearingRules.TierOf(rank.Id, rank.Elo) switch
    {
        HearingTier.Low => new(HearLowStep.Value, HearLowGun.Value, HearLowError.Value, Locates: false),
        HearingTier.Mid => new(HearMidStep.Value, HearMidGun.Value, HearMidError.Value, Locates: true),
        HearingTier.High => new(HearHighStep.Value, HearHighGun.Value, HearHighError.Value, Locates: true),
        _ => new(HearProStep.Value, HearProGun.Value, HearProError.Value, Locates: true)
    };

    // Tells every enemy bot in range what its rank makes of the sound. True if anybody heard it.
    private bool HearSource(CCSPlayerController source, Vector3 pos, bool gunfire, bool silenced, float loudness, float now)
    {
        bool ct = source.Team == CsTeam.CounterTerrorist, heard = false;
        foreach (var u in _cachedUnits)
        {
            if (u.IsCt == ct || !_round.TryGetValue(u.Slot, out var st)) continue;
            var ear = HearingOf(st.Rank);
            var what = HearingRules.Judge(ear, u.Pos, pos, gunfire, silenced, loudness);
            if (what == HeardAs.Nothing) continue;
            heard = true;
            _clearMem.InvalidateNear(u.IsCt, pos, gunfire ? 420f : 300f, now);
            if (what == HeardAs.Alert) { st.NoiseAt = now; continue; }
            NoteDirection(st, u.Pos, pos, now, gunfire, silenced, false);
        }
        return heard;
    }

    private void NoteDirection(BotRoundState st, Vector3 listener, Vector3 source, float now, bool shot, bool silenced, bool hit)
    {
        st.NoiseAt = now;
        var tier = HearingRules.TierOf(st.Rank.Id, st.Rank.Elo);
        var b = BrainOf(st.Slot);
        if (!HearingRules.Replaces(b.Sound, b.LastBearingAt, shot, hit, now)) return;
        var bearing = HearingRules.Direction(tier, listener, source, now, shot, silenced, hit, _rng.NextSingle());
        if (bearing == null) return;
        b.Sound = bearing;
        b.LastBearingAt = now;
        b.NextSoundAt = 0f;
        if (_brainLog) Log($"sound: slot={st.Slot} tier={tier} shot={shot} hit={hit} other_floor={MathF.Abs(source.Z - listener.Z) > HearingRules.OtherFloor} cone={bearing.Value.Cone}");
    }

    private int _soundLooks, _soundKept, _soundLost;

    private bool LookAtSound(BotRoundState st, BrainState b, CCSPlayerPawn pawn, CCSBot brain, Vector3 pos, Vector3 eye, float now)
    {
        if (b.Sound is not { } sound || now < sound.Ready || now < b.NextSoundAt && now <= sound.Until) return false;
        if (NoTrace || !TurnToSound(st, b, sound, pawn, brain, pos, eye, now))
        {
            // The hint stays: the next try comes in a moment, maybe from two steps further on.
            b.NextSoundAt = now + 0.12f;
            if (HearingRules.Keep(sound, false, now)) { _soundKept++; return false; }
            b.Sound = null;
            _soundLost++;
            return false;
        }
        b.Sound = null;
        _soundLooks++;
        return true;
    }

    private bool TurnToSound(BotRoundState st, BrainState b, Bearing sound, CCSPlayerPawn pawn, CCSBot brain, Vector3 pos, Vector3 eye, float now)
    {
        if (now > sound.Until) return false;
        var cause = GazeGate.CauseOf(sound);
        // Not now anyway: no need to measure anything.
        if (!b.Gate.Allows(GazeGate.Wrap(sound.Yaw - pawn.EyeAngles.Y), cause, now)) return false;
        // Prefer a visible learned entrance. With no learned angle, inspect three open rays in the sector.
        Vector3? best = _predictionNav?.Opening(pos, sound.Yaw, sound.Cone);
        float error = best == null ? float.MaxValue : MathF.Abs(GazeGate.Wrap(GazeGate.Yaw(pos, best.Value) - sound.Yaw));
        foreach (var a in b.Open)
        {
            float yaw = GazeGate.Yaw(pos, a.Pos);
            float delta = MathF.Abs(GazeGate.Wrap(yaw - sound.Yaw));
            if (delta < error && HearingRules.InCone(sound, yaw) && MathF.Abs(a.Pos.Z - pos.Z) < 160)
                (best, error) = (a.Pos, delta);
        }
        if (best is { } known && CheckLine(pawn, eye, known + Vector3.UnitZ * EyeHeight) != LineStatus.Clear) best = null;
        for (int i = 0; i < 3 && best == null; i++)
        {
            float yaw = sound.Yaw + (i == 0 ? 0 : i == 1 ? 0.75f : -0.75f) * sound.Cone;
            float free = FreeTo(eye, yaw, 640, eye.Z);
            if (free < 180) continue;
            float a = yaw * MathF.PI / 180;
            best = pos + new Vector3(MathF.Cos(a), MathF.Sin(a), 0) * (free - 16);
        }
        float turn = GazeGate.Wrap((best is { } p ? GazeGate.Yaw(pos, p) : sound.Yaw) - pawn.EyeAngles.Y);
        if (best == null || !b.Gate.Allows(turn, cause, now))
        {
            if (_brainLog) Log($"sound rejected: slot={st.Slot} blocked={best == null} turn={turn:0}");
            return false;
        }
        var before = (b.GazeTarget, b.GazeAt);
        b.GazeTarget = b.GazeAt = best.Value;
        if (!Look(st, b, brain, eye, best.Value, LookHigh, now)) { (b.GazeTarget, b.GazeAt) = before; return false; }
        b.Gate.Turned(turn, cause, now, _rng);
        b.Heard = HearingRules.Remember(HearingRules.TierOf(st.Rank.Id, st.Rank.Elo), sound, best.Value, now);
        (b.GazeId, b.GazeSince, b.GazeUntil, b.HasSteadyGaze, b.LookReason) = (-1, now, now + 1.8f, true, sound.Hit ? "hit" : "noise");
        LoseReadiness(st, b);
        return true;
    }

    private static bool IsSilentStep(CCSPlayerController p)
    {
        if (p.PlayerPawn.Value is not { IsValid: true } pawn) return true;
        var v = pawn.AbsVelocity;
        return HearingRules.IsSilentStep(pawn.IsWalking, new Vector3(v.X, v.Y, v.Z).Length(), pawn.ActualMoveType == MoveType_t.MOVETYPE_LADDER);
    }

    // What a bot learns itself goes into both memories: the short one for turning around and the one it may share.
    private void Learn(Threat threat, bool seen)
    {
        AddThreat(threat);
        _know.Witness(threat.OnlySlot, threat.SourceSlot, threat.ByCt, threat.Pos, threat.At, seen);
    }

    // The real position of an enemy only if he sees him now. Otherwise where he saw or heard him himself a moment ago, never the real one.
    private Vector3? PlaceKnown(CCSPlayerController viewer, CCSPlayerController enemy, bool seen, float now) =>
        seen ? PositionOf(enemy) : viewer.IsBot && _know.Own(viewer.Slot, enemy.Slot) is { } own && now - own.At < 1.5f ? own.Pos : null;

    // ---- the hearing of the game's own bot AI ----

    // What the events said about the last sounds of a player. The bot AI only stores a place and a time.
    private sealed class LastNoise
    {
        public float GunAt = -99f, StepAt = -99f, ObjectiveAt = -99f;
        public bool Silenced, SilentStep;
        public float Loudness = float.MaxValue;
    }

    private const float NoiseMatch = 0.25f;      // largest gap between an event and the noise it left in the bot AI
    private const float ThrownNoiseDist = 400f;  // further away from the player = a grenade, not himself

    private readonly Dictionary<int, LastNoise> _lastNoise = new();
    private readonly Dictionary<int, (float At, float X, float Y)> _judgedNoise = new();
    private readonly int[,] _noiseStats = new int[4, 4]; // [tier, judged/cleared/blurred/kept]

    private LastNoise NoiseOf(int slot) => _lastNoise.TryGetValue(slot, out var n) ? n : _lastNoise[slot] = new LastNoise();

    private void NoteStep(int slot, bool silent, float loudness, float now)
    {
        var n = NoiseOf(slot);
        bool same = now == n.StepAt; // player_footstep and player_sound report the same step
        n.SilentStep = silent && (!same || n.SilentStep);
        n.Loudness = same ? MathF.Max(n.Loudness, loudness) : loudness;
        n.StepAt = now;
    }

    // CCSBot::OnAudibleEvent writes the place of every sound in normal range into the bot, at every rank. IsNoiseHeard turns true
    // after the reaction time, then the bot looks there or investigates. This runs after every tick, so no bot acts on a noise
    // that was not judged. Timestamp 0 is what the game's ForgetNoise does (known from the CS:GO bot code, assumed for CS2).
    // The beep of a planted bomb does not use these fields there, so it stays audible for everybody.
    private void JudgeNativeNoises()
    {
        if (!_fairSenses || _round.Count == 0 || _cachedUnits.Count == 0 || !IsEnabled) return;
        foreach (var u in _cachedUnits)
        {
            if (!_round.TryGetValue(u.Slot, out var st) || !u.Ctrl.IsValid || u.Ctrl.PlayerPawn.Value is not { IsValid: true } pawn || pawn.Bot is not { } brain) continue;
            float at = brain.NoiseTimestamp;
            if (at <= 0f) continue;
            var spot = brain.NoisePosition;
            if (_judgedNoise.GetValueOrDefault(u.Slot) == (at, spot.X, spot.Y)) continue;
            JudgeNativeNoise(st, u.Ctrl, brain, at, new Vector3(spot.X, spot.Y, spot.Z));
            _judgedNoise[u.Slot] = (brain.NoiseTimestamp, spot.X, spot.Y); // read again: cleared or blurred by now
        }
    }

    private void JudgeNativeNoise(BotRoundState st, CCSPlayerController bot, CCSBot brain, float at, Vector3 spot)
    {
        int tier = (int)HearingRules.TierOf(st.Rank.Id, st.Rank.Elo);
        _noiseStats[tier, 0]++;
        // Without a player behind it (world sounds) nothing is given away.
        if (brain.NoiseSource is not { IsValid: true, AbsOrigin: { } o } pawn || PositionOf(bot) is not { } ears
            || pawn.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } source) { _noiseStats[tier, 3]++; return; }

        var ear = HearingOf(st.Rank);
        var n = NoiseOf(source.Slot);
        var kind = MathF.Abs(at - n.ObjectiveAt) <= NoiseMatch ? NoiseKind.Objective
            : MathF.Abs(at - n.GunAt) <= NoiseMatch ? NoiseKind.Gunfire
            : MathF.Abs(at - n.StepAt) <= NoiseMatch && n.SilentStep ? NoiseKind.SilentStep : NoiseKind.Step;
        float loudness = kind == NoiseKind.Step && MathF.Abs(at - n.StepAt) <= NoiseMatch ? n.Loudness : float.MaxValue;
        // The plugin may have heard the same sound already. Both must believe in the same place.
        Threat? own = null;
        foreach (var t in _threats)
            if (t.SourceSlot == source.Slot && t.OnlySlot == st.Slot && t.Weight != DeathWeight && at - t.At is > -0.1f and < 0.6f) own = t;
        var origin = new Vector3(o.X, o.Y, o.Z);
        if (Vector3.Distance(origin, spot) > ThrownNoiseDist) (origin, own) = (spot, null);

        var verdict = HearingRules.JudgeNative(ear, kind, CommSees(bot, source) && ConfirmedSight(bot, source), hitBy: own is { Weight: > 1f }, ears, origin, n.Silenced, loudness, out var heard);
        if (verdict == NoiseVerdict.Keep) { _noiseStats[tier, 3]++; return; }
        brain.BendNoisePositionValid = false; // the bent position was made from the exact one
        // A native gun noise contains the exact position. Only the private bearing may survive.
        if (verdict == NoiseVerdict.Clear || kind == NoiseKind.Gunfire || kind == NoiseKind.Step && BrainOn(st))
        {
            brain.NoiseTimestamp = 0f;
            if (heard == HeardAs.Alert) st.NoiseAt = Server.CurrentTime;
            _noiseStats[tier, 1]++;
            return;
        }
        var believed = own?.Pos ?? HearingRules.Blur(origin, ear.Error, _rng);
        brain.NoisePosition.X = believed.X;
        brain.NoisePosition.Y = believed.Y;
        brain.NoisePosition.Z = believed.Z;
        _noiseStats[tier, 2]++;
    }

    private void LogNoiseStats()
    {
        foreach (var tier in Enum.GetValues<HearingTier>())
        {
            int t = (int)tier;
            if (_noiseStats[t, 0] > 0)
                Log($"hearing stats: tier={tier.ToString().ToLowerInvariant()} judged={_noiseStats[t, 0]} cleared={_noiseStats[t, 1]} blurred={_noiseStats[t, 2]} kept={_noiseStats[t, 3]}");
        }
    }

    private static bool HasHumanNades(string moduleDirectory) => File.Exists(Path.Combine(moduleDirectory, "..", "NadeSystem", "HUMANNADES"));

    // HumanNades has its own memory of enemies and needs the same ears. Low ranks get none: they never locate a sound.
    private void SendHearingToNades()
    {
        if (!HasHumanNades(ModuleDirectory)) return;
        Server.ExecuteCommand("bot_nades_hear reset");
        foreach (var (slot, st) in _round)
        {
            var ear = HearingOf(st.Rank);
            if (!ear.Locates) ear = default;
            Server.ExecuteCommand(string.Create(CultureInfo.InvariantCulture, $"bot_nades_hear {slot} {(int)ear.StepRange} {(int)ear.GunRange} {(int)ear.Error}"));
        }
    }
}
