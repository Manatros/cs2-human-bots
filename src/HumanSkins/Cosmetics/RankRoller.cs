namespace BotRandomizer;

// One player and his rank. Wealth is a standard normal value: 0 is the average of his rank.
// WeaponWealth differs only for the few who spend on the knife and not on weapons, or the other way round.
internal sealed record RankProfile(string Identity, int Elo, RankBand Band, double Wealth, double WeaponWealth, bool NoSkins, double NoSkinsShare);

// Gives a player the things somebody of his rank would own. Everything follows from name, seed and rank:
// first how much he spends, then each item, partly from that and partly by chance.
// The same player with a higher rank owns the same or more, because the random numbers stay the same.
internal sealed class RankRoller
{
    internal const int DefaultMusicKit = 1;
    private static readonly double[] WearLimits = [0, 0.07, 0.15, 0.38, 0.45, 1];

    private readonly CosmeticCatalog _catalog;
    private readonly CharmPlacementCatalog _charmPlacements;
    private readonly PriceTable _prices;
    private readonly WeaponWearAllocator _wearAllocator;
    private readonly Dictionary<ushort, OptionPool<PaintCatalogEntry>> _weapons = [];
    private readonly OptionPool<(ushort Def, KnifePaintCatalogEntry Paint)> _knives;
    private readonly OptionPool<GloveCatalogEntry> _gloves;
    private readonly IReadOnlyList<StickerCatalogEntry>[][] _stickers; // price tier, collection
    private readonly Dictionary<string, double> _noSkinsShare;

    internal RankRoller(CosmeticCatalog catalog, CharmPlacementCatalog charmPlacements, RankTable ranks, PriceTable prices, WeaponWearAllocator wearAllocator)
    {
        _catalog = catalog;
        _charmPlacements = charmPlacements;
        Ranks = ranks;
        _prices = prices;
        _wearAllocator = wearAllocator;

        foreach (var weapon in catalog.Weapons)
        {
            var pool = _weapons[weapon.DefIndex] = new(ranks.WeaponClassLimitsUsd);
            foreach (var paint in weapon.Paints)
            {
                double weight = ranks.RarityWeight.GetValueOrDefault(paint.Rarity, 1) * Popularity(weapon.DefIndex, paint.PaintKit);
                double statTrak = _prices.HasStatTrak(weapon.DefIndex, paint.PaintKit) ? _prices.StatTrakFactor(Camel(paint.Rarity)) : 0;
                AddWears(pool, paint, paint.WearMin, paint.WearMax, weight, statTrak, wear => _prices.WeaponUsd(weapon.DefIndex, paint, wear));
            }
        }

        _knives = new(ranks.KnifeClassLimitsUsd);
        foreach (ushort def in RandomizerAssets.KnifeDefIndexByName.Values)
        {
            if (!catalog.TryGetKnifePaints(def, out var paints)) continue;
            double weight = ranks.KnifeModelWeight.GetValueOrDefault(def.ToString(), ranks.KnifeModelWeight.GetValueOrDefault("other", 1)) / paints.Count;
            foreach (var paint in paints)
                AddWears(_knives, (def, paint), paint.WearMin, paint.WearMax, weight * Popularity(def, paint.PaintKit),
                    _prices.HasStatTrak(def, paint.PaintKit) ? _prices.StatTrakFactor("knife") : 0, wear => _prices.KnifeUsd(def, paint.PaintKit, wear));
        }

        _gloves = new(ranks.KnifeClassLimitsUsd);
        foreach (var glove in catalog.Gloves)
            AddWears(_gloves, glove, glove.WearMin, glove.WearMax, Popularity(glove.DefIndex, glove.PaintKit), 0, wear => _prices.GloveUsd(glove.DefIndex, glove.PaintKit, wear));

        _stickers = Enumerable.Range(0, ranks.StickerTierLimitsUsd.Length + 1).Select(tier => catalog.StickerKits
            .Where(s => ClassOf(_prices.StickerUsd(catalog.StickerCategories[s.Category], s.Finish), ranks.StickerTierLimitsUsd) == tier)
            .GroupBy(s => (s.Category, s.Finish)).Select(g => (IReadOnlyList<StickerCatalogEntry>)g.ToArray()).ToArray()).ToArray();

        _noSkinsShare = ranks.Bands.ToDictionary(band => band.Id, SolveNoSkins);
    }

    internal RankTable Ranks { get; }

    // Lines under "popular" that match no item, so a typing error does not go unnoticed.
    internal IEnumerable<string> UnknownPopular()
    {
        var names = _catalog.Weapons.SelectMany(w => w.Paints.Select(p => _prices.NameOf(w.DefIndex, p.PaintKit)))
            .Concat(RandomizerAssets.KnifeDefIndexByName.Values.SelectMany(def => _catalog.TryGetKnifePaints(def, out var paints) ? paints.Select(p => _prices.NameOf(def, p.PaintKit)) : []))
            .Concat(_catalog.Gloves.Select(g => _prices.NameOf(g.DefIndex, g.PaintKit))).ToArray();
        return Ranks.Popular.Where(p => !names.Any(n => Matches(n, p.Item))).Select(p => p.Item);
    }

    internal RankProfile ProfileOf(string identity, int elo)
    {
        var band = Ranks.BandOf(elo);
        double none = _noSkinsShare[band.Id];
        double wealth = Draw.Normal($"{identity}|wealth");
        double weaponWealth = Draw.Uniform($"{identity}|split") < Ranks.SplitTaste ? Draw.Normal($"{identity}|weaponwealth") : wealth;
        return new RankProfile(identity, elo, band, wealth, weaponWealth, Draw.Uniform($"{identity}|noskins") < none, none);
    }

    internal BotCosmeticLoadout Roll(string identity, int elo, byte team)
    {
        var profile = ProfileOf(identity, elo);
        double knifeLuck = Mix(profile.Wealth, Draw.Normal($"{identity}|knife"), Ranks.PlayerShare);
        double follow = Ranks.GlovesFollowKnife;
        double gloveLuck = Mix(knifeLuck, Draw.Normal($"{identity}|gloves"), follow * follow);
        var agent = RollAgent(profile, team);
        return new BotCosmeticLoadout
        {
            Profile = profile,
            Team = team,
            AgentModel = agent?.ModelPath,
            AgentDefIndex = agent?.DefIndex ?? 0,
            MusicKit = Owns(profile, Luck(profile, "music"), profile.Band.MusicKit, out _) ? Pick(_catalog.MusicKits, $"{identity}|kit") : DefaultMusicKit,
            Knife = RollKnife(profile, knifeLuck),
            Glove = RollGlove(profile, gloveLuck)
        };
    }

    internal WeaponCosmeticSelection? GetOrCreateWeapon(BotCosmeticLoadout loadout, ushort defIndex)
    {
        if (loadout.Weapons.TryGetValue(defIndex, out var existing)) return existing;
        return loadout.Weapons[defIndex] = RollWeapon(loadout.Profile!, defIndex);
    }

    // The price class a draw asked for and the one the weapon can offer: there is no P250 for 1000 USD.
    internal int? WeaponClass(RankProfile profile, ushort defIndex)
        => _catalog.TryGetWeapon(defIndex, out var weapon)
            && Owns(profile, Luck(profile, $"weapon{defIndex}", profile.WeaponWealth), 100 * (1 - Ranks.DefaultShare(profile.Band, weapon.DesignerName)), out double place)
                ? Draw.Index(profile.Band.WeaponPrice, place) : null;

    private WeaponCosmeticSelection? RollWeapon(RankProfile profile, ushort defIndex)
    {
        if (WeaponClass(profile, defIndex) is not int wanted || !_catalog.TryGetWeapon(defIndex, out var weapon)) return null;
        string key = $"{profile.Identity}|{defIndex}";
        if (_weapons[defIndex].Pick(wanted, profile.Band, key) is not { } option) return null;

        var paint = option.Item;
        var stickers = RollStickers(profile, key, ClassOf(option.Usd, Ranks.WeaponClassLimitsUsd), paint.Legacy ? weapon.LegacyStickerSchemaCount : weapon.StickerSchemaCount);
        int tick = (int)Math.Round(WearOf(option, key) * 1000);
        return new WeaponCosmeticSelection(paint.PaintKit, 0, _wearAllocator.Reserve(defIndex, paint, stickers, tick), paint.Legacy,
            stickers, RollCharm(profile, key, defIndex), option.StatTrak ? Kills(profile, key) : null, option.Usd);
    }

    private KnifeSelection? RollKnife(RankProfile profile, double luck)
    {
        if (!Owns(profile, Draw.Cdf(luck), profile.Band.Knife, out double place)) return null;
        string key = $"{profile.Identity}|knife";
        return _knives.Pick(Draw.Index(profile.Band.KnifePrice, place), profile.Band, key) is { } o
            ? new KnifeSelection(o.Item.Def, o.Item.Paint.PaintKit, (float)WearOf(o, key), o.StatTrak ? Kills(profile, key) / 10 : null, o.Usd) : null;
    }

    private GloveSelection? RollGlove(RankProfile profile, double luck)
    {
        if (!Owns(profile, Draw.Cdf(luck), profile.Band.Gloves, out double place)) return null;
        string key = $"{profile.Identity}|gloves";
        return _gloves.Pick(Draw.Index(profile.Band.GlovePrice, place), profile.Band, key) is { } o
            ? new GloveSelection(o.Item.DefIndex, o.Item.PaintKit, (float)WearOf(o, key), o.Usd) : null;
    }

    // Agents: the richer the player, the more likely an expensive one.
    private AgentDefinition? RollAgent(RankProfile profile, byte team)
    {
        if (!Owns(profile, Luck(profile, $"agent{team}"), profile.Band.Agent, out double place)) return null;
        var agents = (team == RandomizerAssets.CounterTerroristTeam ? RandomizerAssets.CounterTerroristAgents : RandomizerAssets.TerroristAgents)
            .Where(a => a.DefIndex != 0).OrderBy(a => _prices.AgentUsd.GetValueOrDefault(a.DefIndex, 8)).ThenBy(a => a.DefIndex).ToArray();
        var weights = agents.Select((_, i) => Math.Exp(-4 * Math.Abs((i + 0.5) / agents.Length - place))).ToArray();
        return agents[Draw.Index(weights, Draw.Uniform($"{profile.Identity}|agentpick{team}"))];
    }

    private IReadOnlyList<StickerSelection> RollStickers(RankProfile profile, string key, int priceClass, int places)
    {
        if (places <= 0 || Draw.Uniform($"{key}|stickers") >= profile.Band.Stickers / 100) return [];
        int count = Math.Min(places, Draw.Index(Ranks.StickerCount, Draw.Uniform($"{key}|stickercount")) + 1);
        int tier = Draw.Index(Ranks.StickerTiersByWeaponPrice[priceClass], Draw.Uniform($"{key}|stickertier"));
        while (tier > 0 && _stickers[tier].Length == 0) tier--;
        var groups = _stickers[tier];
        if (groups.Length == 0) return [];
        var group = groups[Draw.Index(groups.Select(g => Math.Sqrt(g.Count)).ToArray(), Draw.Uniform($"{key}|stickergroup"))];
        bool same = count == 1 || group.Count < count || Draw.Uniform($"{key}|stickersame") * 100 < CosmeticRoller.GetRepeatChance(count);
        var left = group.ToList();
        var result = new StickerSelection[count];
        for (int i = 0; i < count; i++)
        {
            var sticker = same && i > 0 ? null : Pick(left, $"{key}|sticker{i}");
            if (sticker != null) left.Remove(sticker);
            result[i] = new StickerSelection(sticker?.DefIndex ?? result[0].DefIndex, i, (uint)i);
        }
        return result;
    }

    private KeychainSelection? RollCharm(RankProfile profile, string key, ushort defIndex)
    {
        if (_catalog.KeychainDefinitions.Count == 0 || Draw.Uniform($"{key}|charm") >= profile.Band.Charm / 100) return null;
        uint definition = Pick(_catalog.KeychainDefinitions, $"{key}|charmpick");
        uint? sticker = definition == CosmeticRoller.StickerSlabDefinition ? Pick(_stickers.First(t => t.Length > 0)[0], $"{key}|slab").DefIndex : null;
        CharmPlacement? place = _charmPlacements.TryGetPlacements(defIndex, out var places) ? Pick(places, $"{key}|charmplace") : null;
        return new KeychainSelection(definition, 1 + (int)(Draw.Uniform($"{key}|charmseed") * CosmeticRoller.MaximumKeychainSeed), Sticker: sticker, X: place?.X, Y: place?.Y, Z: place?.Z);
    }

    private double Luck(RankProfile profile, string item, double? wealth = null) => Draw.Cdf(Mix(wealth ?? profile.Wealth, Draw.Normal($"{profile.Identity}|{item}"), Ranks.PlayerShare));

    // Joins two standard normal values so that the result is standard normal again.
    private static double Mix(double shared, double own, double share) => Math.Sqrt(share) * shared + Math.Sqrt(1 - share) * own;

    // The share counts for all players of the rank. Those without any skin are taken out first, so the others own a little more.
    // place: 0 = just made it into the owners, 1 = the richest of them.
    private static bool Owns(RankProfile profile, double luck, double percent, out double place)
    {
        double share = Math.Min(1, percent / 100 / (1 - profile.NoSkinsShare));
        place = share > 0 ? Math.Clamp((luck - (1 - share)) / share, 0, 1) : 0;
        return !profile.NoSkins && share > 0 && luck >= 1 - share;
    }

    private static int Kills(RankProfile profile, string key) => (int)Math.Clamp(profile.Band.StatTrakKills * Math.Exp(1.2 * Draw.Normal($"{key}|kills")), 0, 99999);

    private double WearOf<T>(Option<T> option, string key)
    {
        double low = Math.Max(option.WearMin, WearLimits[option.Wear]), high = Math.Min(option.WearMax, WearLimits[option.Wear + 1] - (option.Wear < 4 ? 0.001 : 0));
        return low + (Math.Max(low, high) - low) * Draw.Uniform($"{key}|wear");
    }

    // Some bots own nothing by plain bad luck. The fixed group without skins is so much smaller that both together give the share of the table.
    private double SolveNoSkins(RankBand band)
    {
        double target = band.NoSkins / 100;
        if (target <= 0) return 0;
        var defaults = _catalog.Weapons.GroupBy(w => Ranks.DefaultShare(band, w.DesignerName)).Select(g => (Share: g.Key, Count: g.Count())).ToArray();
        double noKnife = 1 - band.Knife / 100, limit = Math.Min(target, Math.Min(noKnife, defaults.Min(d => d.Share)));
        double low = 0, high = limit;
        for (int step = 0; step < 30; step++)
        {
            double fixedShare = (low + high) / 2;
            if (fixedShare + (1 - fixedShare) * Unlucky(fixedShare) < target) low = fixedShare;
            else high = fixedShare;
        }
        return (low + high) / 2;

        double Unlucky(double fixedShare)
        {
            double weapons = 0, together = 0, norm = 0, own = Math.Sqrt(Math.Max(1e-6, 1 - Ranks.PlayerShare));
            for (double z = -6; z <= 6; z += 0.1)
            {
                double density = Math.Exp(-z * z / 2), all = density;
                foreach (var (share, count) in defaults) all *= Math.Pow(Default(share, z), count);
                weapons += all;
                together += all * Default(noKnife, z);
                norm += density;
            }
            return ((1 - Ranks.SplitTaste) * together + Ranks.SplitTaste * weapons * (noKnife - fixedShare) / (1 - fixedShare)) / norm;

            double Default(double share, double z) => Draw.Cdf((Draw.Quantile((share - fixedShare) / (1 - fixedShare)) - Math.Sqrt(Ranks.PlayerShare) * z) / own);
        }
    }

    private void AddWears<T>(OptionPool<T> pool, T item, float min, float max, double weight, double statTrakFactor, Func<int, double?> priceOf)
    {
        for (int wear = 0; wear < 5; wear++)
        {
            double share = WearShareOf(min, max, wear);
            if (share > 0 && priceOf(wear) is double usd) pool.Add(new Option<T>(item, wear, min, max, usd, weight * share, false), statTrakFactor);
        }
    }

    // The table holds the shares for a skin with the full range from 0 to 1. A skin with a smaller range spreads the same numbers over it.
    private double WearShareOf(double min, double max, int wear)
    {
        double from = Math.Max(min, WearLimits[wear]), to = Math.Min(max, WearLimits[wear + 1]), range = max - min;
        if (to - from < 0.0015 || range <= 0) return 0;
        return Below((to - min) / range) - Below((from - min) / range);

        double Below(double part)
        {
            double sum = 0;
            for (int i = 0; i < 5; i++) sum += Ranks.WearShare[i] * Math.Clamp((part - WearLimits[i]) / (WearLimits[i + 1] - WearLimits[i]), 0, 1);
            return sum;
        }
    }

    private double Popularity(ushort def, int paint)
    {
        string name = _prices.NameOf(def, paint);
        return Ranks.Popular.FirstOrDefault(p => Matches(name, p.Item))?.Weight ?? 1;
    }

    // "Karambit | Doppler" also means its phases.
    private static bool Matches(string name, string item) => name == item || name.StartsWith(item + " (", StringComparison.Ordinal);

    private static string Camel(CosmeticRarity rarity) => char.ToLowerInvariant(rarity.ToString()[0]) + rarity.ToString()[1..];

    private static T Pick<T>(IReadOnlyList<T> values, string key) => values[Math.Min(values.Count - 1, (int)(Draw.Uniform(key) * values.Count))];

    internal static int ClassOf(double usd, double[] limits) => limits.Count(limit => usd >= limit);

    internal sealed record Option<T>(T Item, int Wear, double WearMin, double WearMax, double Usd, double Weight, bool StatTrak)
    {
        internal bool StatTrakExists { get; init; }
    }

    // Everything a slot can hold, sorted by price class, once plain and once with StatTrak.
    private sealed class OptionPool<T>(double[] limits)
    {
        private readonly List<Option<T>>[] _plain = [.. limits.Append(0).Select(_ => new List<Option<T>>())];
        private readonly List<Option<T>>[] _statTrak = [.. limits.Append(0).Select(_ => new List<Option<T>>())];

        internal void Add(Option<T> option, double statTrakFactor)
        {
            _plain[ClassOf(option.Usd, limits)].Add(option with { StatTrakExists = statTrakFactor > 0 });
            if (statTrakFactor <= 0) return;
            double usd = option.Usd * statTrakFactor;
            _statTrak[ClassOf(usd, limits)].Add(option with { Usd = usd, StatTrak = true, StatTrakExists = true });
        }

        internal Option<T>? Pick(int wanted, RankBand band, string key)
        {
            int priceClass = Enumerable.Range(0, _plain.Length).Where(c => _plain[c].Count > 0).OrderBy(c => c <= wanted ? wanted - c : 100 + c).DefaultIfEmpty(-1).First();
            if (priceClass < 0) return null;
            var option = From(_plain[priceClass], band, $"{key}|skin");
            return option.StatTrakExists && _statTrak[priceClass].Count > 0 && Draw.Uniform($"{key}|stattrak") < band.StatTrak / 100
                ? From(_statTrak[priceClass], band, $"{key}|stskin") : option;
        }

        private static Option<T> From(List<Option<T>> options, RankBand band, string key)
            => options[Draw.Index(options.Select(o => o.Weight * band.WearFactor[o.Wear]).ToArray(), Draw.Uniform(key))];
    }
}
