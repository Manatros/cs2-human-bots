using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NadeSystem;

public partial class NadeSystemPlugin : BasePlugin
{
    // ═══════════════════════════════════════════════════════════
    //  Normal mode/ more mode decision system
    // ═══════════════════════════════════════════════════════════

    // * Runs situational checks before attempting a replay
    private void TryConditionalReplay(CCSPlayerController bot, GrenadeData g,
        List<CCSPlayerController> allControllers, FlashTargetEvaluation? flashEvaluation = null)
    {
        var pawn = bot.PlayerPawn?.Value;
        if (pawn == null || !pawn.IsValid) return;
        if (!PassesSituationalCheck(bot, pawn, g, g.GrenadeType, allControllers, flashEvaluation))
        {
            // Probability attempt cooldown
            if (g.GrenadeType.Equals("smoke", StringComparison.OrdinalIgnoreCase))
            {
                _smokeCooldownBots.Add((uint)bot.Index);
                AddTimer(1f, () => _smokeCooldownBots.Remove((uint)bot.Index));
            }
            return;
        }
        TryReplay(bot, g, allControllers);
    }

    // * Evaluates combat, information, probability, and mode-specific rules
    private bool PassesSituationalCheck(
        CCSPlayerController bot, CCSPlayerPawn pawn, GrenadeData g, string gtype,
        List<CCSPlayerController> allControllers, FlashTargetEvaluation? flashEvaluation)
    {
        //  He / Molotov decision
        if (gtype is "he" or "molotov" or "incgrenade")
        {
            // No HE/molotov within 1s of this bot firing.
            if (FiredRecently(bot, 1f)) return false;
            if (!HarmfulThrowIsSafe(bot, pawn, g, allControllers)) return false;

            float lx = g.LandingPosition.X, ly = g.LandingPosition.Y, lz = g.LandingPosition.Z;
            // HumanNades: the target is where this bot believes an enemy is, or a common spot.
            if (KnownNear(bot, g.LandingPosition, 200f) is { } known)
            {
                // A noise alone is worth a grenade only now and then.
                if (!known.Seen && !RollOnce(bot, g, 0.35f)) return false;
                _throwReason = known.Seen ? "seen" : "heard";
            }
            else if (!RollPreparation(bot, pawn, g)) return false;
            //  Don't throw molotov into smoke
            if (gtype == "molotov")
            {
                float now = Server.CurrentTime;
                foreach (var cd in _cooldowns)
                {
                    if (cd.ExpiresAt <= now) continue;
                    var smokeRecord = FindMapGrenade(cd.GrenadeId, "smoke");
                    if (smokeRecord == null) continue;
                    float sx = smokeRecord.LandingPosition.X;
                    float sy = smokeRecord.LandingPosition.Y;
                    float sz = smokeRecord.LandingPosition.Z;
                    float ddx = lx - sx, ddy = ly - sy, ddz = lz - sz;
                    if (ddx*ddx + ddy*ddy + ddz*ddz < 200f * 200f) return false;
                }
            }
        }

        // Flash decision
        if (gtype == "flash")
        {
            if (!PassesTeamAndScheduleCheck(bot, g)) return false;

            // HumanNades: the caller has already matched the flash with believed positions or rolled for a preparation throw.
            var evaluation = flashEvaluation ?? EvaluateFlashTargets(bot, g, allControllers);
            if (evaluation.Blindable == 0 && _throwReason is not ("prep" or "plan")) return false;
        }

        // Smoke decision
        if (gtype == "smoke")
        {
            if (!PassesTeamAndScheduleCheck(bot, g)) return false;
            float lx = g.LandingPosition.X, ly = g.LandingPosition.Y, lz = g.LandingPosition.Z;

            //  Smoke Overlap Check < 250u
            bool tooClose = _cooldowns
                .Where(c => c.ExpiresAt > Server.CurrentTime)
                .Select(c => FindMapGrenade(c.GrenadeId))
                .Any(d => d != null
                       && string.Equals(d.GrenadeType, "smoke", StringComparison.OrdinalIgnoreCase)
                       && Dist3D(lx, ly, lz, d.LandingPosition.X, d.LandingPosition.Y, d.LandingPosition.Z) < 250f);
            if (tooClose) return false;

            // Normal/Less mode: allow Ts up to 2 early opening/anti-push smokes (Mid/choke control), CTs 1 right after freezeend.
            if ((_botNadesMode == "normal" || _botNadesMode == "less") && _freezeEndTime > 0f && Server.CurrentTime - _freezeEndTime < 5f)
            {
                _earlySmokeCountByTeam.TryGetValue(bot.TeamNum, out int cnt);
                int earlyCap = bot.TeamNum == (int)CsTeam.Terrorist ? 2 : 1;
                if (cnt >= earlyCap) return false;
            }

            // HumanNades: smokes need a known enemy in range, a planned target or a preparation roll.
            bool knownInRange = KnownNear(bot, g.LandingPosition, 2200f) != null;

            // If bomb is planted, only smokes at the bomb (if this bot could know where it is) or towards a known enemy make sense.
            var bombEntity = Utilities
                .FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4")
                .FirstOrDefault();
            if (bombEntity != null && bombEntity.IsValid)
            {
                var bp = bombEntity.AbsOrigin;
                var ownPos = pawn.AbsOrigin;
                bool knowsBomb = bp != null && (bot.TeamNum == (int)CsTeam.Terrorist
                    || (ownPos != null && Dist3D(ownPos.X, ownPos.Y, ownPos.Z, bp.X, bp.Y, bp.Z) <= 1500f)
                    || KnownNear(bot, new Vec3 { X = bp.X, Y = bp.Y, Z = bp.Z }, 1200f) != null);
                bool atBomb = knowsBomb && bp != null && Dist3D(lx, ly, lz, bp.X, bp.Y, bp.Z) <= 1000f;
                if (!atBomb && KnownNear(bot, g.LandingPosition, 1000f) == null) return false;
            }
            if (!knownInRange || PlanWeight(bot.TeamNum, g.LandingPosition) > 0f)
            {
                if (RollPreparation(bot, pawn, g)) return true;
                if (!knownInRange) return false;
            }
            _throwReason = "known";

            // Probability
            var allAlive = allControllers
                .Where(p => p.IsValid && p.PawnIsAlive
                    && ((int)p.TeamNum == 2 || (int)p.TeamNum == 3))
                .ToList();

            int totalFriends = allAlive.Count(p => (int)p.TeamNum == bot.TeamNum);
            int totalEnemies = allAlive.Count(p => (int)p.TeamNum != bot.TeamNum);
            if (totalFriends == 0 || totalEnemies == 0) return false;

            var botPos = pawn.AbsOrigin;
            int nearbyFriend = 0, nearbyEnemy = 0;
            if (botPos != null)
            {
                foreach (var p in allAlive)
                {
                    var pp = GetActiveLivePawn(p)?.AbsOrigin;
                    if (pp == null) continue;
                    if (Dist3D(botPos.X, botPos.Y, botPos.Z, pp.X, pp.Y, pp.Z) > 800f) continue;
                    if ((int)p.TeamNum == bot.TeamNum) nearbyFriend++;
                }
                nearbyEnemy = Math.Min(totalEnemies, KnownCount(bot, new Vec3 { X = botPos.X, Y = botPos.Y, Z = botPos.Z }, 800f));
            }

            // (nearbyFriend+yourself) / totalFriends + nearbyEnemy / totalEnemies
            float threshold = (float)nearbyFriend / totalFriends * 0.5f
                            + (float)nearbyEnemy  / totalEnemies * 0.5f;
            if (threshold < 1f && Random.Shared.NextDouble() >= threshold) return false;
        }

        return true;
    }
    // Nades that only trigger at round start
    // * Validates team tags and early-round throw schedules
    private bool PassesTeamAndScheduleCheck(CCSPlayerController bot, GrenadeData g)
    {
        if (string.IsNullOrEmpty(g.TeamTag)) return true;

        string botTeamTag = bot.TeamNum == (int)CsTeam.CounterTerrorist ? "CT" : "T";
        if (g.TeamTag != botTeamTag) return false;

        string scheduleKey = $"{Server.MapName.ToLower()}_{g.TeamTag}";
        if (ThrowSchedule.TryGetValue(scheduleKey, out float maxSecs))
        {
            if (_freezeEndTime <= 0f) return false;
            if (Server.CurrentTime - _freezeEndTime > maxSecs) return false;
        }

        return true;
    }

    // HumanNades: counts believed enemy positions the flash can reach. Nobody knows where an enemy is looking.
    private FlashTargetEvaluation EvaluateFlashTargets(CCSPlayerController bot, GrenadeData g,
        List<CCSPlayerController> allControllers)
    {
        int total = allControllers.Count(p => p.IsValid && (int)p.TeamNum is 2 or 3 && (int)p.TeamNum != bot.TeamNum && GetActiveLivePawn(p) != null);
        int blindable = 0;
        foreach (var b in KnownEnemies(bot))
        {
            if (Dist3D(b.X, b.Y, b.Z, g.LandingPosition.X, g.LandingPosition.Y, g.LandingPosition.Z) > 1100f) continue;
            if (FlashHasLoS(g.LandingPosition, b.X, b.Y, b.Z + 64f)) blindable++;
        }
        return new FlashTargetEvaluation(Math.Min(blindable, total), total);
    }
    private string? _flashHeld; // why the last ordered or tried flash stayed in the hand
    private const float FlashFlight = 1.5f;

    // HumanNades: a player does not throw a flash that blinds himself and his own team. Where the mates are, he knows from his radar.
    // lead = seconds until the burst. Each of them counts where he is now and where he runs to, whichever is worse.
    private bool FlashIsSafe(CCSPlayerController bot, GrenadeData g, List<CCSPlayerController> all, float lead)
    {
        _flashHeld = null;
        var at = g.LandingPosition;
        float self = 0f, mates = 0f, enemies = 0f;
        foreach (var p in all)
        {
            if (!p.IsValid || p.TeamNum != bot.TeamNum || GetActiveLivePawn(p) is not { AbsOrigin: { } o } pawn) continue;
            float eyeZ = o.Z + EyeZOf(pawn), yaw = pawn.EyeAngles.Y;
            float blind = MathF.Max(Exposed(o.X, o.Y, eyeZ, yaw), Exposed(o.X + pawn.AbsVelocity.X * lead * 0.5f, o.Y + pawn.AbsVelocity.Y * lead * 0.5f, eyeZ, yaw));
            if (p.Index == bot.Index) self = blind; else mates += blind;
        }
        if (!HumanNadeRules.FlashHurtsTeam(self, mates, 0f)) return true;
        // Nobody knows where an enemy looks, so he counts as half turned away.
        foreach (var b in KnownEnemies(bot))
            if (Dist3D(b.X, b.Y, b.Z, at.X, at.Y, at.Z) <= 1100f && FlashHasLoS(at, b.X, b.Y, b.Z + 64f))
                enemies += HumanNadeRules.BlindSeconds(Dist3D(b.X, b.Y, b.Z, at.X, at.Y, at.Z), 60f);
        if (!HumanNadeRules.FlashHurtsTeam(self, mates, enemies)) return true;
        _flashHeld = "team_in_flash";
        Server.PrintToConsole(FormattableString.Invariant($"[HumanNades] flash held team={(bot.TeamNum == 2 ? "T" : "CT")} reason={_throwReason} self={self:0.0} mates={mates:0.0} enemies={enemies:0.0}"));
        return false;

        float Exposed(float x, float y, float z, float yaw)
        {
            float off = MathF.Atan2(at.Y - y, at.X - x) * 180f / MathF.PI - yaw;
            off = MathF.Abs(MathF.IEEERemainder(off, 360f));
            float blind = HumanNadeRules.BlindSeconds(Dist3D(x, y, z, at.X, at.Y, at.Z), off);
            return blind > 0.3f && FlashHasLoS(at, x, y, z) ? blind : 0f;
        }
    }

    // HumanNades: refuses molotovs/HEs that land on the thrower or teammates, or have a wall/doorframe directly in front of release.
    private bool HarmfulThrowIsSafe(CCSPlayerController bot, CCSPlayerPawn pawn, GrenadeData g, List<CCSPlayerController> all)
    {
        var origin = pawn.AbsOrigin;
        if (origin == null) return false;
        float eyeZ = EyeZOf(pawn);
        float dx = origin.X - g.ProjectilePosition.X, dy = origin.Y - g.ProjectilePosition.Y, dz = origin.Z + eyeZ - g.ProjectilePosition.Z;
        if (!HumanNadeRules.IsHarmfulHandRange(g.GrenadeType, dx, dy, dz)) return false;

        var botPos = new System.Numerics.Vector3(origin.X, origin.Y, origin.Z);
        var botVel = new System.Numerics.Vector3(pawn.AbsVelocity.X, pawn.AbsVelocity.Y, pawn.AbsVelocity.Z);
        var landing = new System.Numerics.Vector3(g.LandingPosition.X, g.LandingPosition.Y, g.LandingPosition.Z);
        var mates = new List<System.Numerics.Vector3>();
        foreach (var p in all)
        {
            if (!p.IsValid || p.Index == bot.Index || p.TeamNum != bot.TeamNum) continue;
            if (GetActiveLivePawn(p) is { AbsOrigin: { } mo })
                mates.Add(new System.Numerics.Vector3(mo.X, mo.Y, mo.Z));
        }
        if (!HumanNadeRules.IsHarmfulLandingSafe(g.GrenadeType, landing, botPos, botVel, mates)) return false;

        // Check 64u forward along initial throw velocity so an offset or moving bot never bounces a molotov/HE off a wall onto its feet.
        var vel = new System.Numerics.Vector3(g.ProjectileVelocity.X, g.ProjectileVelocity.Y, g.ProjectileVelocity.Z);
        float speed = vel.Length();
        if (speed > 1f)
        {
            var eye = new System.Numerics.Vector3(origin.X, origin.Y, origin.Z + eyeZ);
            var rec = new System.Numerics.Vector3(g.ProjectilePosition.X, g.ProjectilePosition.Y, g.ProjectilePosition.Z);
            var rel = HumanNadeRules.ReleaseOrigin(eye, rec);
            var ahead = rel + (vel / speed) * 64f;
            try
            {
                var opts = new TraceOptions { InteractsWith = Contents.Solid | Contents.Window | Contents.CsgoMoveable | Contents.PhysicsProp };
                var res = Trace.TraceEndShape(new Vector(rel.X, rel.Y, rel.Z), new Vector(ahead.X, ahead.Y, ahead.Z), pawn, opts);
                if (res.DidHit() || res.IsAllSolid || res.Fraction < 1f) return false;
            }
            catch { return false; }
        }
        return true;
    }

    // Returns true if LandingPosition has unobstructed LoS to the given eye point.
    // Include moving doors and props, ignore players
    // * Checks world-only line of sight from a flash to an eye position
    private bool FlashHasLoS(Vec3 landing, float eyeX, float eyeY, float eyeZ)
    {
        try
        {
            var start = new Vector(landing.X, landing.Y, landing.Z);
            var end   = new Vector(eyeX, eyeY, eyeZ);

            var opts = new TraceOptions { InteractsWith = Contents.Solid | Contents.Window | Contents.PassBullets | Contents.CsgoMoveable | Contents.PhysicsProp | Contents.BlockLos };
            var res = Trace.TraceEndShape(start, end, options: opts);

            return res.Fraction == 1f && !res.DidHit() && !res.IsAllSolid;
        }
        catch
        {
            return false;
        }
    }
    // Post-throw probability for flash for this bot in 12 seconds
    // * Maps the blindable enemy ratio to a replay probability
    private float GetFlashRatioThreshold(int blindable, int total)
    {
        if (total == 0) return 0f;
        // 1/1, 2/2, 3/3, 4/4, 5/5, 4/5 → 100%
        if (blindable == total) return 1f;
        if (blindable == 4 && total == 5) return 1f;
        if (blindable == 3 && total == 4) return 0.9f;
        if (blindable == 2 && total == 3) return 0.8f;
        if (blindable == 3 && total == 5) return 0.7f;
        if (blindable == 2 && total == 4) return 0.6f;
        if (blindable == 1 && total == 2) return 0.6f;
        if (blindable == 2 && total == 5) return 0.5f;
        if (blindable == 1 && total == 3) return 0.3f;
        if (blindable == 1 && total == 4) return 0.2f;
        if (blindable == 1 && total == 5) return 0.1f;
        return 0f;
    }
}
