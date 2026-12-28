using System.Numerics;

namespace HumanBots;

public enum CtBombIntelState { None, CarrierDownCheck, ConfirmedOnGround }

public readonly record struct CtBombKnowledge(Vector3 Pos, CtBombIntelState State, float ObservedAt);

// Fair CT dropped-C4 intelligence, pre-plant clutch site gambles, T bomb-explosion escape,
// and safe weapon upgrade/drop decisions. Pure logic with zero game API for full offline unit testing.
public sealed class CtBombIntel
{
    public const float ConfirmedExpiry = 28f;
    public const float CarrierCheckExpiry = 12f;

    public CtBombIntelState State { get; private set; }
    public Vector3 BelievedPos { get; private set; }
    public float ObservedAt { get; private set; } = -99f;
    public int WitnessSlot { get; private set; } = -1;
    private readonly Dictionary<int, float> _knownFrom = new();

    public void Reset()
    {
        State = CtBombIntelState.None;
        BelievedPos = default;
        ObservedAt = -99f;
        WitnessSlot = -1;
        _knownFrom.Clear();
    }

    // A CT personally saw the C4 carrier die: marks a temporary check location, NOT confirmed ground C4 (the bomb can bounce/fly).
    public void WitnessCarrierKill(int ctSlot, Vector3 lastSeenPos, float now, IEnumerable<(int Slot, float Delay)>? ctListeners = null)
    {
        if (State == CtBombIntelState.ConfirmedOnGround && now - ObservedAt < 3f) return;
        State = CtBombIntelState.CarrierDownCheck;
        BelievedPos = lastSeenPos;
        ObservedAt = now;
        WitnessSlot = ctSlot;
        _knownFrom[ctSlot] = now;
        if (ctListeners != null)
            foreach (var (slot, delay) in ctListeners)
                if (slot != ctSlot) _knownFrom[slot] = MathF.Min(_knownFrom.GetValueOrDefault(slot, float.MaxValue), now + MathF.Max(0f, delay));
    }

    // A living CT actually has line-of-sight to the CWeaponC4 entity on the ground (true landed position).
    public void WitnessDroppedBomb(int ctSlot, Vector3 actualC4Pos, float now, IEnumerable<(int Slot, float Delay)>? ctListeners = null)
    {
        State = CtBombIntelState.ConfirmedOnGround;
        BelievedPos = actualC4Pos;
        ObservedAt = now;
        WitnessSlot = ctSlot;
        _knownFrom[ctSlot] = now;
        if (ctListeners != null)
            foreach (var (slot, delay) in ctListeners)
                if (slot != ctSlot) _knownFrom[slot] = MathF.Min(_knownFrom.GetValueOrDefault(slot, float.MaxValue), now + MathF.Max(0f, delay));
    }

    // A CT visually confirmed the believed C4 spot is now empty (unobserved T pickup): clear CT intel cleanly without leaking T's new location.
    public void WitnessEmptySpot(float now)
    {
        if (State == CtBombIntelState.None) return;
        Reset();
    }

    public CtBombKnowledge? KnownTo(int ctSlot, float now)
    {
        if (State == CtBombIntelState.None) return null;
        float expiry = State == CtBombIntelState.ConfirmedOnGround ? ConfirmedExpiry : CarrierCheckExpiry;
        if (now - ObservedAt > expiry) { Reset(); return null; }
        if (!_knownFrom.TryGetValue(ctSlot, out float from) || now < from) return null;
        return new CtBombKnowledge(BelievedPos, State, ObservedAt);
    }
}

public static class BombIntelRules
{
    public const float SafeBlastHealthy = 1380f;
    public const float SafeBlastLowHp = 1750f;
    public const float KnifeRunSpeed = 235f;

    // Select CTs to guard/rotate toward a visually confirmed dropped C4:
    // nearest CT guards directly from cover; additional CTs rotate toward approaches while keeping an anchor when possible.
    public static List<(int Slot, bool PrimaryGuard)> SelectBombGuards(
        IReadOnlyList<(int Slot, Vector3 Pos, bool Stubborn)> cts, Vector3 c4Pos, int rankElo)
    {
        var result = new List<(int Slot, bool PrimaryGuard)>();
        if (cts.Count == 0) return result;
        var ordered = cts.OrderBy(c => Vector3.Distance(c.Pos, c4Pos)).ToList();
        result.Add((ordered[0].Slot, true));
        int maxRotators = rankElo < 9000 ? 1 : ordered.Count >= 4 ? 2 : ordered.Count >= 2 ? 1 : 0;
        int added = 0;
        for (int i = 1; i < ordered.Count && added < maxRotators; i++)
        {
            if (ordered[i].Stubborn) continue;
            // Keep at least one anchor if 3+ CTs are alive and one stays unallocated.
            if (ordered.Count >= 3 && result.Count >= ordered.Count - 1) break;
            result.Add((ordered[i].Slot, false));
            added++;
        }
        return result;
    }

    // Pre-plant CT 1vX clutch site gamble: occasionally pick one site stealthily to ambush the planter.
    public static float ClutchGambleChance(int rankElo, int tAlive)
    {
        if (tAlive <= 0) return 0f;
        float baseChance = rankElo switch
        {
            < 8000 => 0.14f,
            < 14000 => 0.26f,
            < 20000 => 0.38f,
            _ => 0.48f
        };
        return tAlive >= 2 ? MathF.Min(0.62f, baseChance + 0.10f) : baseChance;
    }

    public static float SafeBlastRadius(int hp, int armor) => hp <= 48 || armor <= 0 ? SafeBlastLowHp : SafeBlastHealthy;

    // Terrorists escape the blast radius when the bomb can no longer be defused (all CTs dead or too little time left)
    // so they survive with rifles/armor and preserve economy.
    public static bool ShouldEscapeExplosion(
        float distToBomb, float c4Left, int hp, int armor, int ctAlive, bool anyCtCanDefuse, int weaponValue)
    {
        if (c4Left <= 0.1f) return false;
        if (ctAlive > 0 && anyCtCanDefuse) return false;
        if (weaponValue < 950 && armor < 50) return false;
        float safe = SafeBlastRadius(hp, armor);
        float need = safe - distToBomb;
        if (need <= 50f) return false;
        float travelSec = need / KnifeRunSpeed + 1.4f;
        return c4Left <= MathF.Max(travelSec + 2.5f, 6.5f);
    }

    public static int WeaponValue(string? shortName)
    {
        if (string.IsNullOrEmpty(shortName)) return 0;
        return shortName.ToLowerInvariant() switch
        {
            "awp" => 4750,
            "scar20" or "g3sg1" => 5000,
            "m249" => 5200,
            "aug" => 3300,
            "sg556" => 3000,
            "m4a1" => 3100,
            "m4a1_silencer" => 2900,
            "ak47" => 2700,
            "p90" => 2350,
            "famas" => 2050,
            "galilar" => 1800,
            "ssg08" or "negev" => 1700,
            "mp7" or "mp5sd" => 1500,
            "xm1014" => 2000,
            "mag7" => 1300,
            "mp9" or "ump45" => 1250,
            "bizon" => 1400,
            "nova" or "sawedoff" or "mac10" => 1050,
            "deagle" => 700,
            "revolver" => 600,
            "fiveseven" or "tec9" or "cz75a" => 500,
            "p250" or "elite" => 300,
            _ => 0
        };
    }

    public static bool ShouldPickupUpgrade(
        string? ownPrimary, string groundWeapon, float dist, float nearestKnownEnemy, bool roundOver, bool teammateNeedsDrop)
    {
        if (!roundOver && nearestKnownEnemy < 1150f) return false;
        float maxDist = roundOver ? 580f : 420f;
        if (dist > maxDist) return false;
        int groundVal = WeaponValue(groundWeapon);
        if (groundVal < 1050) return false;
        int ownVal = WeaponValue(ownPrimary);
        if (ownVal == 0) return true;
        if (groundVal >= ownVal + 550) return true;
        // Carry out a high-value rifle/AWP to drop for a broke teammate next round if safer/better.
        return teammateNeedsDrop && groundVal >= 2700 && groundVal > ownVal;
    }
}
