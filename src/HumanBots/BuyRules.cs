namespace HumanBots;

// Which grenades a player buys. No game API in this file. Numbers: 37 Premier matches, inventories three seconds after the freeze time.
// Players with a rifle or an AWP carried 2.4 to 2.8 grenades below 8,000 Elo and 2.7 to 3.2 above. Half of them had all four.
internal readonly record struct BuyObservation(bool Primary, bool Rifle, bool NewArmor, int Spent);
internal enum ActualBuy { Unknown, Save, Force, Full }

public static class BuyRules
{
    internal static ActualBuy Classify(IReadOnlyCollection<BuyObservation> team)
    {
        if (team.Count == 0) return ActualBuy.Unknown;
        // One player without a rifle does not turn a full buy into a force.
        if (team.Count(p => p.Rifle) * 5 >= team.Count * 4) return ActualBuy.Full;
        var spend = team.Select(p => p.Spent).Order().ToArray();
        double median = (spend[(spend.Length - 1) / 2] + spend[spend.Length / 2]) / 2.0;
        if (team.All(p => !p.Primary && !p.NewArmor) && median <= 500 && spend[^1] <= 750)
            return ActualBuy.Save;
        return team.Count(p => p.Primary || p.NewArmor || p.Spent > 750) * 2 > team.Count
            ? ActualBuy.Force : ActualBuy.Unknown;
    }

    public static readonly string[] Types = ["smoke", "flash", "he", "molotov"];

    public static int Cost(string type, bool isCt) => type switch { "flash" => 200, "smoke" or "he" => 300, "molotov" => isCt ? 500 : 400, _ => 300 };

    public static string Alias(string type, bool isCt) => type switch
    {
        "smoke" => "smokegrenade", "flash" => "flashbang", "he" => "hegrenade", _ => isCt ? "incgrenade" : "molotov"
    };

    // The type of a weapon name without "weapon_", or null.
    public static string? TypeOf(string weapon) => weapon switch
    {
        "smokegrenade" => "smoke", "flashbang" => "flash", "hegrenade" => "he", "molotov" or "incgrenade" => "molotov", _ => null
    };

    // In a saving round people do not walk in with a pistol and full pockets. They spend what is not needed for a real buy next round.
    // 1,900 is what a lost round brings at least after the first one, 4,200 is a rifle with armour and some grenades.
    public static int Spare(int money, bool awper) => Math.Max(0, money + 1900 - (awper ? 5400 : 4200));

    // What he buys with that, without grenades.
    public static string[] LightBuy(int spare, bool isCt, bool hasArmor) =>
        spare >= (hasArmor ? 0 : 650) + (isCt ? 1250 : 1050) ? hasArmor ? [isCt ? "mp9" : "mac10"] : [isCt ? "mp9" : "mac10", "vest"]
        : spare >= (hasArmor ? 300 : 950) ? hasArmor ? ["p250"] : ["p250", "vest"]
        : spare >= 300 ? ["p250"] : [];

    // How many he wants to carry. utility = 0..1, his own skill with grenades.
    public static int Wanted(int elo, float utility, Random rng)
    {
        float full = (elo < 8000 ? 0.40f : 0.50f) + (utility - 0.5f) * 0.3f, none = (elo < 8000 ? 0.16f : 0.12f) - (utility - 0.5f) * 0.12f;
        float r = rng.NextSingle();
        if (r < none) return 0;
        if (r >= 1f - full) return 4;
        float rest = (r - none) / MathF.Max(0.01f, 1f - full - none);
        return rest < 0.24f ? 1 : rest < 0.6f ? 2 : 3;
    }

    // What he buys with the money that is left after gun and armour. carried = what he kept from the last round.
    public static List<string> Shop(int wanted, int budget, bool isCt, IReadOnlyCollection<string> carried, Random rng)
    {
        var bag = carried.ToList();
        var bought = new List<string>();
        while (bag.Count < Math.Min(wanted, 4))
        {
            float sum = 0f;
            var options = new List<(string Type, float Weight)>();
            foreach (string type in Types)
            {
                int has = bag.Count(b => b == type);
                if (has >= (type == "flash" ? 2 : 1) || Cost(type, isCt) > budget) continue;
                float w = type switch { "smoke" => 1.2f, "flash" => has == 0 ? 1.2f : 0.45f, "he" => 1f, _ => isCt ? 0.75f : 0.7f };
                options.Add((type, w));
                sum += w;
            }
            if (options.Count == 0) break;
            float r = rng.NextSingle() * sum;
            string pick = options[^1].Type;
            foreach (var (type, w) in options) if ((r -= w) <= 0f) { pick = type; break; }
            bag.Add(pick);
            bought.Add(pick);
            budget -= Cost(pick, isCt);
        }
        return bought;
    }
}
