// HumanNades, a change to CS2-Bot-NadeSystem (AGPL-3.0, see LICENSE and CHANGES.md).
// Bots throw at what they saw, heard or were told, or at a common spot in preparation. Never at an unknown real position.
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace NadeSystem;

public partial class NadeSystemPlugin : BasePlugin
{
    private readonly record struct Belief(float X, float Y, float Z, float At, bool Seen, int Team);
    // Range for steps, range for shots and position error of one bot, sent by HumanBots according to its rank.
    private readonly record struct Ears(float Step, float Gun, float Error);
    private readonly record struct NadePlan(Vec3 Target, float Radius, float Until, float Weight);

    private const float BeliefSeconds = 8f;
    private const float PreparationSeconds = 20f;
    private const float HearingBlur = 250f; // only without HumanBots
    private const float SilencedFactor = 900f / 2200f;
    private const float OtherFloor = 160f;
    private const float QuietSpeed = 135f;

    // What a player saw or heard himself, by his slot and the enemy index. Without HumanBots the whole team may use it.
    private readonly Dictionary<(int Slot, uint Enemy), Belief> _beliefs = new();
    // What HumanBots allows on top, see bot_nades_tell. Radar = the bot notices what teammates see of this enemy.
    private readonly record struct RadarGrant(float From, float GivenAt);
    private readonly Dictionary<(int Slot, uint Enemy), (Belief Belief, float From)> _told = new();
    private readonly Dictionary<(int Slot, uint Enemy), RadarGrant> _radar = new();
    private readonly Dictionary<uint, float> _lastSeen = new();
    private const float ContactGap = 3f; // unseen for longer = a new contact, HumanBots decides again
    private readonly Dictionary<int, List<NadePlan>> _plans = new() { [2] = new(), [3] = new() };
    private readonly Dictionary<int, Ears> _ears = new(); // by slot
    private readonly Dictionary<(uint Bot, string Id), float> _preparationRolls = new();
    private readonly Dictionary<uint, float> _lastPreparation = new();
    private string _throwReason = "known";

    private void ResetBeliefs()
    {
        _beliefs.Clear();
        ForgetShared();
        foreach (var p in _plans.Values) p.Clear();
        _preparationRolls.Clear();
        _lastPreparation.Clear();
    }

    private void ForgetPlayer(uint index)
    {
        foreach (var key in _beliefs.Keys.Where(k => k.Enemy == index).ToList()) _beliefs.Remove(key);
        foreach (var key in _told.Keys.Where(k => k.Enemy == index).ToList()) _told.Remove(key);
        foreach (var key in _radar.Keys.Where(k => k.Enemy == index).ToList()) _radar.Remove(key);
        _lastSeen.Remove(index);
    }

    private void ForgetListener(int slot)
    {
        _ears.Remove(slot);
        foreach (var key in _beliefs.Keys.Where(k => k.Slot == slot).ToList()) _beliefs.Remove(key);
        foreach (var key in _told.Keys.Where(k => k.Slot == slot).ToList()) _told.Remove(key);
        foreach (var key in _radar.Keys.Where(k => k.Slot == slot).ToList()) _radar.Remove(key);
    }

    private void ForgetShared()
    {
        _told.Clear();
        _radar.Clear();
        _lastSeen.Clear();
    }

    private void UpdateBeliefs(List<CCSPlayerController> all)
    {
        var alive = all.Where(p => p.IsValid && (int)p.TeamNum is 2 or 3 && GetActiveLivePawn(p) != null).ToList();
        float now = Server.CurrentTime;
        foreach (var key in _radar.Where(r => now - MathF.Max(r.Value.GivenAt, _lastSeen.GetValueOrDefault(r.Key.Enemy, -99f)) > ContactGap).Select(r => r.Key).ToList())
            _radar.Remove(key);
        foreach (var enemy in alive)
        {
            var at = GetActiveLivePawn(enemy)?.AbsOrigin;
            if (at == null) continue;
            uint index = (uint)enemy.Index;
            var seen = new Belief(at.X, at.Y, at.Z, now, true, 5 - enemy.TeamNum);
            foreach (var p in alive)
                if (p.TeamNum != enemy.TeamNum && EnemySeesTarget(p, enemy)) { _beliefs[(p.Slot, index)] = seen; _lastSeen[index] = now; }
        }
    }

    // A sound gives a direction and a rough distance, not a position.
    private void HearSound(CCSPlayerController source, Vector origin, float radius, bool gunfire = false, bool silenced = false)
    {
        if ((int)source.TeamNum is not (2 or 3)) return;
        int team = 5 - source.TeamNum;
        float now = Server.CurrentTime;
        uint index = (uint)source.Index;
        if (_ears.Count > 0)
        {
            // Each bot listens for itself and keeps it for itself.
            foreach (var p in Utilities.GetPlayers())
            {
                if (!p.IsValid || !p.IsBot || p.TeamNum != team || !_ears.TryGetValue(p.Slot, out var ears) || GetActiveLivePawn(p)?.AbsOrigin is not { } o) continue;
                if (_beliefs.TryGetValue((p.Slot, index), out var mine) && now - mine.At < 0.5f) continue;
                float reach = MathF.Min(radius, gunfire ? ears.Gun * (silenced ? SilencedFactor : 1f) : ears.Step);
                if (MathF.Abs(o.Z - origin.Z) > OtherFloor) reach *= 0.5f;
                if (reach > 0f && Dist3D(o.X, o.Y, o.Z, origin.X, origin.Y, origin.Z) <= reach) Believe(p.Slot, ears.Error);
            }
            return;
        }
        if (gunfire) return; // without HumanBots only player_sound counts, as before
        if (_beliefs.Any(b => b.Key.Enemy == index && b.Value.Team == team && now - b.Value.At < 0.5f)) return;
        var listener = Utilities.GetPlayers().FirstOrDefault(p => p.IsValid && (int)p.TeamNum == team
            && GetActiveLivePawn(p)?.AbsOrigin is { } o && Dist3D(o.X, o.Y, o.Z, origin.X, origin.Y, origin.Z) <= radius);
        if (listener != null) Believe(listener.Slot, HearingBlur);

        void Believe(int slot, float error)
        {
            float angle = Random.Shared.NextSingle() * MathF.Tau, off = MathF.Sqrt(Random.Shared.NextSingle()) * error;
            _beliefs[(slot, index)] = new Belief(origin.X + MathF.Cos(angle) * off, origin.Y + MathF.Sin(angle) * off, origin.Z, now, false, team);
        }
    }

    private static bool IsSilentStep(CCSPlayerPawn pawn)
    {
        if (pawn.IsWalking) return true;
        var v = pawn.AbsVelocity;
        return pawn.ActualMoveType != MoveType_t.MOVETYPE_LADDER && MathF.Sqrt(v.X * v.X + v.Y * v.Y + v.Z * v.Z) < QuietSpeed;
    }

    private static bool IsGun(string weapon) => !(weapon.Contains("knife") || weapon.Contains("bayonet") || weapon.Contains("grenade")
        || weapon.Contains("flashbang") || weapon.Contains("molotov") || weapon.Contains("decoy") || weapon.Contains("taser") || weapon.Contains("c4"));

    private void CmdNadesHear(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null) return; // server console and plugins only
        if (info.GetArg(1) == "reset") { _ears.Clear(); ForgetShared(); return; }
        var v = new int[4];
        for (int i = 0; i < 4; i++)
            if (!int.TryParse(info.GetArg(i + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out v[i]) || v[i] < 0)
            {
                Server.PrintToConsole("[HumanNades] Usage: bot_nades_hear reset | <slot> <step range> <gunfire range> <position error>");
                return;
            }
        _ears[v[0]] = new Ears(v[1], v[2], v[3]);
    }

    // HumanBots decides who notices the radar and who listens to a call. This plugin only knows who saw what.
    private void CmdNadesTell(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null) return; // server console and plugins only
        var v = new int[4];
        for (int i = 0; i < 4; i++)
            if (!int.TryParse(info.GetArg(i + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out v[i]))
            {
                Server.PrintToConsole("[HumanNades] Usage: bot_nades_tell <slot> <speaker slot, -1 = radar> <enemy slot> <delay ms>");
                return;
            }
        float now = Server.CurrentTime, from = now + Math.Max(0, v[3]) / 1000f;
        var key = (v[0], (uint)(v[2] + 1)); // entity index = slot + 1
        if (v[1] < 0) _radar[key] = new RadarGrant(from, now);
        else
        {
            var listener = Utilities.GetPlayerFromSlot(v[0]);
            var speaker = Utilities.GetPlayerFromSlot(v[1]);
            var enemy = Utilities.GetPlayerFromSlot(v[2]);
            if (listener is not { IsValid: true, TeamNum: 2 or 3 } || speaker is not { IsValid: true }
                || enemy is not { IsValid: true } || speaker.TeamNum != listener.TeamNum || enemy.TeamNum != 5 - listener.TeamNum) return;
            var data = new float[5];
            if (info.ArgCount != 10) return;
            for (int i = 0; i < data.Length; i++)
                if (!float.TryParse(info.GetArg(i + 5), NumberStyles.Float, CultureInfo.InvariantCulture, out data[i]) || !float.IsFinite(data[i])) return;
            if (data[3] > now || from - data[3] > 6f) return;
            _told[key] = (new Belief(data[0], data[1], data[2], data[3], data[4] == 1, listener.TeamNum), from);
        }
    }

    // The newest thing one player can use per enemy. team 0 = only what is his own or was told.
    private Dictionary<uint, Belief> KnownTo(int slot, int team)
    {
        var known = new Dictionary<uint, Belief>();
        float now = Server.CurrentTime;
        foreach (var (key, b) in _beliefs)
            if (key.Slot == slot || b.Team == team && (_ears.Count == 0
                || b.Seen && _radar.TryGetValue((slot, key.Enemy), out var radar) && now >= radar.From)) Add(key.Enemy, b);
        foreach (var (key, told) in _told)
            if (key.Slot == slot && told.Belief.Team == team && now >= told.From && now - told.Belief.At <= 6f) Add(key.Enemy, told.Belief);
        return known;

        void Add(uint enemy, Belief b)
        {
            if (now - b.At <= BeliefSeconds && (!known.TryGetValue(enemy, out var old) || b.At > old.At)) known[enemy] = b;
        }
    }

    private IEnumerable<Belief> KnownEnemies(CCSPlayerController bot) => KnownTo(bot.Slot, bot.TeamNum).Values;

    private static float Uncertainty(Belief b) => MathF.Min(400f, (b.Seen ? 0f : 100f) + 60f * (Server.CurrentTime - b.At));

    private Belief? KnownNear(CCSPlayerController bot, Vec3 at, float radius)
    {
        Belief? best = null;
        foreach (var b in KnownEnemies(bot))
            if (Dist3D(b.X, b.Y, b.Z, at.X, at.Y, at.Z) <= radius + Uncertainty(b) && (best is not { } o || b.At > o.At)) best = b;
        return best;
    }

    private int KnownCount(CCSPlayerController bot, Vec3 at, float radius) =>
        KnownEnemies(bot).Count(b => Dist3D(b.X, b.Y, b.Z, at.X, at.Y, at.Z) <= radius);

    private Belief? KnownPosition(CCSPlayerController bot, CCSPlayerController enemy) =>
        KnownTo(bot.Slot, bot.TeamNum).TryGetValue((uint)enemy.Index, out var b) ? b : null;

    private float PlanWeight(int team, Vec3 landing)
    {
        float best = 0f;
        if (_plans.TryGetValue(team, out var plans))
            foreach (var p in plans)
                if (p.Until > Server.CurrentTime && Dist3D(p.Target.X, p.Target.Y, p.Target.Z, landing.X, landing.Y, landing.Z) <= p.Radius)
                    best = MathF.Max(best, p.Weight);
        return best;
    }

    // One decision per bot and lineup, so standing on a spot does not turn a small chance into a certain throw.
    private bool RollPreparation(CCSPlayerController bot, CCSPlayerPawn pawn, GrenadeData g)
    {
        if (!FacesThrowDirection(pawn, g)) return false;
        float now = Server.CurrentTime;
        var key = ((uint)bot.Index, g.Id);
        if (_preparationRolls.TryGetValue(key, out float next) && now < next) return false;
        _preparationRolls[key] = now + PreparationSeconds;
        float plan = PlanWeight(bot.TeamNum, g.LandingPosition);
        float chance = g.GrenadeType switch { "he" => 0.09f, "molotov" => 0.13f, "flash" => 0.18f, _ => 0.30f };
        if (_botNadesMode == "more") chance *= 1.5f;
        if (_botNadesMode == "less") chance *= 0.6f;
        chance = MathF.Max(chance, plan * g.GrenadeType switch { "smoke" => 0.7f, "flash" => 0.35f, _ => 0.2f });
        chance *= _preparationShare[bot.TeamNum & 3];
        if (Random.Shared.NextDouble() >= chance) return false;
        // Nobody empties his whole belt into nowhere.
        if (_lastPreparation.TryGetValue((uint)bot.Index, out float last) && now - last < 14f) return false;
        _lastPreparation[(uint)bot.Index] = now;
        _throwReason = plan > 0f ? "plan" : "prep";
        return true;
    }

    private bool RollOnce(CCSPlayerController bot, GrenadeData g, float chance)
    {
        var key = ((uint)bot.Index, "heard:" + g.Id);
        if (_preparationRolls.TryGetValue(key, out float next) && Server.CurrentTime < next) return false;
        _preparationRolls[key] = Server.CurrentTime + 8f;
        return Random.Shared.NextDouble() < chance;
    }

    // dist_enemy is for the test log only. No decision uses it.
    private void LogThrow(CCSPlayerController bot, GrenadeData g)
    {
        float nearest = Utilities.GetPlayers().Where(p => p.IsValid && (int)p.TeamNum is 2 or 3 && p.TeamNum != bot.TeamNum)
            .Select(p => GetActiveLivePawn(p)?.AbsOrigin).Where(o => o != null)
            .Select(o => Dist3D(o!.X, o.Y, o.Z, g.LandingPosition.X, g.LandingPosition.Y, g.LandingPosition.Z)).DefaultIfEmpty(-1f).Min();
        Server.PrintToConsole($"[HumanNades] throw type={g.GrenadeType} team={(bot.TeamNum == 2 ? "T" : "CT")} reason={_throwReason} dist_enemy={(int)nearest}");
    }

    private void CmdNadesPlan(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null) return; // server console and plugins only
        var v = new float[6];
        for (int i = 0; i < 6; i++)
            if (!float.TryParse(info.GetArg(i + 2), NumberStyles.Float, CultureInfo.InvariantCulture, out v[i]))
            {
                Server.PrintToConsole("[HumanNades] Usage: bot_nades_plan <t|ct> x y z radius seconds weight%");
                return;
            }
        var plans = _plans[info.GetArg(1).Equals("ct", StringComparison.OrdinalIgnoreCase) ? 3 : 2];
        plans.RemoveAll(p => p.Until <= Server.CurrentTime);
        plans.Add(new NadePlan(new Vec3 { X = v[0], Y = v[1], Z = v[2] }, v[3], Server.CurrentTime + v[4], Math.Clamp(v[5] / 100f, 0f, 1f)));
    }
}
