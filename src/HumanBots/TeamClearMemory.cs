using System.Numerics;

namespace HumanBots;

public readonly record struct ClearedCell(int X, int Y, int Z, Vector3 Center, float ClearedAt, int ClearedBySlot);

public readonly record struct WatchedSector(int Slot, Vector3 Origin, float Yaw, Vector3 Target, float At, bool ConfirmedLastEnemy);

public readonly record struct TeammateAngleCheck(bool DropAngle, bool StartleShot);

// Strictly team-private memory of cleared rooms/areas and currently watched teammate sectors.
// No game API in this file so every team-isolation, expiry, invalidation, trust, and sector-splitting rule is unit-tested offline.
public sealed class TeamClearMemory
{
    public const float CellSize = 192f;
    public const float CellHeight = 128f;
    public const float OwnClearExpiry = 14f;
    public const float SectorStaleSeconds = 2.0f;
    public const float SectorMaxDist = 580f;
    public const float SectorAngleCone = 28f;

    private readonly Dictionary<(int X, int Y, int Z), ClearedCell>[] _cells = [new(), new()]; // 0 = T, 1 = CT
    private readonly Dictionary<int, WatchedSector>[] _sectors = [new(), new()];               // 0 = T, 1 = CT

    private static int Side(bool isCt) => isCt ? 1 : 0;

    public static (int X, int Y, int Z) KeyOf(Vector3 pos) =>
        ((int)MathF.Floor(pos.X / CellSize), (int)MathF.Floor(pos.Y / CellSize), (int)MathF.Floor(pos.Z / CellHeight));

    public void Clear()
    {
        _cells[0].Clear();
        _cells[1].Clear();
        _sectors[0].Clear();
        _sectors[1].Clear();
    }

    public void ForgetSlot(int slot)
    {
        _sectors[0].Remove(slot);
        _sectors[1].Remove(slot);
    }

    // Marks the cell (and optional visually swept point ahead) as clear for THIS team only.
    public void MarkCleared(bool isCt, int slot, Vector3 pos, float now)
    {
        var key = KeyOf(pos);
        _cells[Side(isCt)][key] = new ClearedCell(key.X, key.Y, key.Z, pos, now, slot);
    }

    // Any enemy sighting, gunshot/footstep, or teammate death invalidates cleared cells near that threat for THIS team only.
    public void InvalidateNear(bool isCt, Vector3 threatPos, float radius, float now)
    {
        var map = _cells[Side(isCt)];
        if (map.Count == 0) return;
        float rSq = radius * radius;
        List<(int, int, int)>? drop = null;
        foreach (var (k, cell) in map)
        {
            if (Vector3.DistanceSquared(cell.Center, threatPos) <= rSq || now - cell.ClearedAt > 25f)
                (drop ??= []).Add(k);
        }
        if (drop == null) return;
        foreach (var k in drop) map.Remove(k);
    }

    // How long a player trusts a teammate's cleared-room call scales with rank.
    public static float TeammateTrustWindow(int rankElo) => rankElo switch
    {
        < 8000 => 6f,
        < 14000 => 10f,
        < 21000 => 14f,
        _ => 18f
    };

    // Probability/confidence that this rank trusts a teammate's room clear instead of re-clearing it.
    public static float TeammateTrustChance(int rankElo) =>
        Math.Clamp((rankElo - 4000f) / 22000f, 0.15f, 0.96f);

    // True if this cell is trusted clear by this bot on this team.
    // Deterministic trustRoll (0..1) lets unit tests and runtime callers apply rank-scaled trust cleanly.
    public bool IsTrustedClear(bool isCt, int viewerSlot, Vector3 pos, float now, int rankElo, float trustRoll = 0f)
    {
        if (!_cells[Side(isCt)].TryGetValue(KeyOf(pos), out var cell)) return false;
        float age = now - cell.ClearedAt;
        if (age < 0f) return false;
        if (cell.ClearedBySlot == viewerSlot) return age <= OwnClearExpiry;
        return age <= TeammateTrustWindow(rankElo) && trustRoll < TeammateTrustChance(rankElo);
    }

    // Records which angle/sector this bot is actively watching for its own team.
    public void ReportSector(bool isCt, int slot, Vector3 origin, float yaw, Vector3 target, float now, bool confirmedLastEnemy)
    {
        _sectors[Side(isCt)][slot] = new WatchedSector(slot, origin, GazeGate.Wrap(yaw), target, now, confirmedLastEnemy);
    }

    // Higher ranks split sectors so two nearby teammates don't stare down the exact same angle
    // unless the last remaining enemy is confirmed to be at that exact angle.
    public bool IsAngleCoveredByTeammate(bool isCt, int viewerSlot, Vector3 origin, Vector3 candidateTarget, float now, int rankElo, bool confirmedLastEnemy)
    {
        if (confirmedLastEnemy || rankElo < 11000) return false;
        float myYaw = GazeGate.Yaw(origin, candidateTarget);
        foreach (var (slot, sec) in _sectors[Side(isCt)])
        {
            if (slot == viewerSlot || now - sec.At > SectorStaleSeconds) continue;
            if (Vector3.Distance(origin, sec.Origin) > SectorMaxDist) continue;
            bool sameDirection = MathF.Abs(GazeGate.Wrap(sec.Yaw - myYaw)) <= SectorAngleCone;
            bool sameTarget = Vector3.Distance(sec.Target, candidateTarget) <= 220f;
            if (sameDirection || sameTarget) return true;
        }
        return false;
    }

    // Evaluates a teammate unexpectedly stepping into an angle the bot is watching expecting an enemy.
    // Always drops the redundant angle; rare rank-scaled startle misfire only when tense and delayed ID fails.
    public static TeammateAngleCheck EvaluateTeammateEntry(
        float angleOffDeg, float distance, bool expectingEnemy, float composureSkill, float roll)
    {
        if (angleOffDeg > 24f || distance > 900f) return new TeammateAngleCheck(DropAngle: false, StartleShot: false);
        if (!expectingEnemy) return new TeammateAngleCheck(DropAngle: true, StartleShot: false);
        // Very rare natural startle misfire: ~4.5% at lowest composure down to ~0.5% at pro composure.
        float startleChance = SkillRules.Mix(0.045f, 0.005f, Math.Clamp(composureSkill, 0f, 1f));
        return new TeammateAngleCheck(DropAngle: true, StartleShot: roll < startleChance);
    }
}
