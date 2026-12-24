// HumanNades, a change to CS2-Bot-NadeSystem (AGPL-3.0, see LICENSE and CHANGES.md).
// Bots throw at what their team saw or heard, or at a common spot in preparation. Never at an unknown real position.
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
    private readonly record struct Belief(float X, float Y, float Z, float At, bool Seen);
    private readonly record struct NadePlan(Vec3 Target, float Radius, float Until, float Weight);

    private const float BeliefSeconds = 8f;
    private const float PreparationSeconds = 20f;
    private const float HearingBlur = 250f;

    // [team that knows it][enemy index]
    private readonly Dictionary<int, Dictionary<uint, Belief>> _beliefs = new() { [2] = new(), [3] = new() };
    private readonly Dictionary<int, List<NadePlan>> _plans = new() { [2] = new(), [3] = new() };
    private readonly Dictionary<(uint Bot, string Id), float> _preparationRolls = new();
    private readonly Dictionary<uint, float> _lastPreparation = new();
    private string _throwReason = "known";

    private void ResetBeliefs()
    {
        foreach (var b in _beliefs.Values) b.Clear();
        foreach (var p in _plans.Values) p.Clear();
        _preparationRolls.Clear();
        _lastPreparation.Clear();
    }

    private void ForgetPlayer(uint index)
    {
        foreach (var b in _beliefs.Values) b.Remove(index);
    }

    private void UpdateBeliefs(List<CCSPlayerController> all)
    {
        var alive = all.Where(p => p.IsValid && (int)p.TeamNum is 2 or 3 && GetActiveLivePawn(p) != null).ToList();
        float now = Server.CurrentTime;
        foreach (var enemy in alive)
        {
            var at = GetActiveLivePawn(enemy)?.AbsOrigin;
            if (at == null) continue;
            if (alive.Any(p => p.TeamNum != enemy.TeamNum && EnemySeesTarget(p, enemy)))
                _beliefs[5 - enemy.TeamNum][(uint)enemy.Index] = new Belief(at.X, at.Y, at.Z, now, true);
        }
    }

    // A sound gives a direction and a rough distance, not a position.
    private void HearSound(CCSPlayerController source, Vector origin, float radius)
    {
        if ((int)source.TeamNum is not (2 or 3)) return;
        int team = 5 - source.TeamNum;
        float now = Server.CurrentTime;
        uint index = (uint)source.Index;
        if (_beliefs[team].TryGetValue(index, out var old) && now - old.At < 0.5f) return;
        bool heard = Utilities.GetPlayers().Any(p => p.IsValid && (int)p.TeamNum == team
            && GetActiveLivePawn(p)?.AbsOrigin is { } o && Dist3D(o.X, o.Y, o.Z, origin.X, origin.Y, origin.Z) <= radius);
        if (!heard) return;
        float angle = Random.Shared.NextSingle() * MathF.Tau, off = MathF.Sqrt(Random.Shared.NextSingle()) * HearingBlur;
        _beliefs[team][index] = new Belief(origin.X + MathF.Cos(angle) * off, origin.Y + MathF.Sin(angle) * off, origin.Z, now, false);
    }

    private IEnumerable<Belief> KnownEnemies(int team) => _beliefs.TryGetValue(team, out var known)
        ? known.Values.Where(b => Server.CurrentTime - b.At <= BeliefSeconds) : [];

    private static float Uncertainty(Belief b) => MathF.Min(400f, (b.Seen ? 0f : 100f) + 60f * (Server.CurrentTime - b.At));

    private Belief? KnownNear(int team, Vec3 at, float radius)
    {
        Belief? best = null;
        foreach (var b in KnownEnemies(team))
            if (Dist3D(b.X, b.Y, b.Z, at.X, at.Y, at.Z) <= radius + Uncertainty(b) && (best is not { } o || b.At > o.At)) best = b;
        return best;
    }

    private int KnownCount(int team, Vec3 at, float radius) =>
        KnownEnemies(team).Count(b => Dist3D(b.X, b.Y, b.Z, at.X, at.Y, at.Z) <= radius);

    private Belief? KnownPosition(int team, CCSPlayerController enemy) =>
        _beliefs.TryGetValue(team, out var known) && known.TryGetValue((uint)enemy.Index, out var b) && Server.CurrentTime - b.At <= BeliefSeconds ? b : null;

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
        float chance = g.GrenadeType switch { "he" => 0.05f, "molotov" => 0.09f, "flash" => 0.12f, _ => 0.25f };
        if (_botNadesMode == "more") chance *= 1.5f;
        if (_botNadesMode == "less") chance *= 0.6f;
        chance = MathF.Max(chance, plan * g.GrenadeType switch { "smoke" => 0.7f, "flash" => 0.35f, _ => 0.2f });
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
