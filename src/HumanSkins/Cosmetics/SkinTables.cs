using System.Text.Json;
using System.Text.Json.Serialization;

namespace BotRandomizer;

// skin_ranks.json: what a rank owns.
internal sealed class RankTable
{
    public required double[] WeaponClassLimitsUsd { get; init; }
    public required double[] KnifeClassLimitsUsd { get; init; }
    public required RankBand[] Bands { get; init; }
    public required Dictionary<string, int> RankElo { get; init; }
    public required Dictionary<string, string[]> WeaponGroups { get; init; }
    public double PlayerShare { get; init; } = 0.7;
    public double GlovesFollowKnife { get; init; } = 0.9;
    public double SplitTaste { get; init; } = 0.1;
    public required double[] WearShare { get; init; }
    public required Dictionary<CosmeticRarity, double> RarityWeight { get; init; }
    public required Dictionary<string, double> KnifeModelWeight { get; init; }
    public required double[] StickerCount { get; init; }
    public required double[] StickerTierLimitsUsd { get; init; }
    public required double[][] StickerTiersByWeaponPrice { get; init; }
    public required PopularItem[] Popular { get; init; }

    internal RankBand BandOf(int elo) => Bands.Last(band => elo >= band.MinElo || band == Bands[0]);

    // Accepts the rank names of HumanBots (p15k, c_ge, pro) and a plain number.
    internal bool TryGetElo(string? rank, out int elo)
    {
        elo = 0;
        rank = rank?.Trim().ToLowerInvariant();
        return !string.IsNullOrEmpty(rank) && (RankElo.TryGetValue(rank, out elo) || int.TryParse(rank, out elo) && elo >= 0);
    }

    internal double DefaultShare(RankBand band, string designerName)
    {
        foreach (var (group, weapons) in WeaponGroups)
            if (weapons.Contains(designerName) && band.Default.TryGetValue(group, out double share)) return share / 100.0;
        return band.Default["rare"] / 100.0;
    }

    internal static RankTable Load(string path)
    {
        var table = SkinFile.Read<RankTable>(path);
        if (table.Bands.Length == 0 || table.Bands[0].MinElo != 0) throw new InvalidDataException("bands must start with minElo 0");
        for (int i = 0; i < table.Bands.Length; i++)
        {
            var b = table.Bands[i];
            if (i > 0 && b.MinElo <= table.Bands[i - 1].MinElo) throw new InvalidDataException($"band {b.Id}: minElo must rise");
            if (!b.Default.ContainsKey("rare")) throw new InvalidDataException($"band {b.Id}: default.rare is missing");
            foreach (double share in b.Default.Values.Concat([b.NoSkins, b.Knife, b.Gloves, b.StatTrak, b.Stickers, b.Agent, b.MusicKit, b.Charm]))
                if (!(share is >= 0 and <= 100)) throw new InvalidDataException($"band {b.Id}: a share is not between 0 and 100");
            Weights(b.WeaponPrice, table.WeaponClassLimitsUsd.Length + 1, $"band {b.Id}: weaponPrice");
            Weights(b.KnifePrice, table.KnifeClassLimitsUsd.Length + 1, $"band {b.Id}: knifePrice");
            Weights(b.GlovePrice, table.KnifeClassLimitsUsd.Length + 1, $"band {b.Id}: glovePrice");
            Weights(b.WearFactor, 5, $"band {b.Id}: wearFactor");
        }
        Weights(table.WearShare, 5, "wearShare");
        Weights(table.StickerCount, 5, "stickerCount");
        if (table.StickerTiersByWeaponPrice.Length != table.WeaponClassLimitsUsd.Length + 1) throw new InvalidDataException("stickerTiersByWeaponPrice needs one line per weapon price class");
        foreach (var line in table.StickerTiersByWeaponPrice) Weights(line, table.StickerTierLimitsUsd.Length + 1, "stickerTiersByWeaponPrice");
        if (table.PlayerShare is < 0 or > 1 || table.GlovesFollowKnife is < 0 or > 1 || table.SplitTaste is < 0 or > 1) throw new InvalidDataException("playerShare, glovesFollowKnife and splitTaste go from 0 to 1");
        return table;
    }

    private static void Weights(double[]? values, int count, string label)
    {
        if (values?.Length != count || values.Any(v => !(v >= 0)) || values.Sum() <= 0) throw new InvalidDataException($"{label} needs {count} values of 0 or more");
    }
}

internal sealed class RankBand
{
    public required string Id { get; init; }
    public required int MinElo { get; init; }
    public required double NoSkins { get; init; }
    public required Dictionary<string, double> Default { get; init; }
    public required double Knife { get; init; }
    public required double Gloves { get; init; }
    public required double StatTrak { get; init; }
    public required double Stickers { get; init; }
    public required double Agent { get; init; }
    public required double MusicKit { get; init; }
    public required double Charm { get; init; }
    public required double[] WeaponPrice { get; init; }
    public required double[] KnifePrice { get; init; }
    public required double[] GlovePrice { get; init; }
    public required double[] WearFactor { get; init; }
    public required double StatTrakKills { get; init; }
}

internal sealed record PopularItem(string Item, double Weight);

// skin_prices.json and skin_names.json: rough prices in USD, no network access.
internal sealed class PriceTable
{
    private readonly PriceDocument _doc;
    private readonly Dictionary<ushort, NameEntry> _names;
    private readonly Dictionary<(ushort, int), double?[]> _single = [];
    private readonly Dictionary<ushort, double> _knifeFactor;
    private readonly Dictionary<int, double?[]> _knifeFinish = [];
    private readonly Dictionary<(string, StickerFinish), double> _stickerCollection;
    private readonly Dictionary<ushort, HashSet<int>> _statTrak;

    private PriceTable(PriceDocument doc, Dictionary<ushort, NameEntry> names)
    {
        _doc = doc;
        _names = names;
        foreach (var line in doc.WeaponOverrides.Concat(doc.KnifeOverrides).Concat(doc.Gloves)) _single[(line.Def, line.Paint)] = Wears(line.Usd, line.Item);
        _knifeFactor = doc.KnifeModels.ToDictionary(m => m.Def, m => m.Factor);
        foreach (var finish in doc.KnifeFinishes)
            foreach (int paint in finish.Paints) _knifeFinish[paint] = Wears(finish.Usd, finish.Finish);
        foreach (var rule in doc.WeaponRules.Values.SelectMany(group => group)) Wears(rule.Value, rule.Key.ToString());
        _stickerCollection = doc.StickerCollections.ToDictionary(c => (c.Collection, c.Finish), c => c.Usd);
        _statTrak = names.ToDictionary(n => n.Key, n => n.Value.StatTrak.ToHashSet());
        AgentUsd = doc.Agents.ToDictionary(a => a.Def, a => a.Usd);
    }

    internal IReadOnlyDictionary<ushort, double> AgentUsd { get; }

    internal static PriceTable Load(string pricePath, string namePath)
        => new(SkinFile.Read<PriceDocument>(pricePath), SkinFile.Read<Dictionary<ushort, NameEntry>>(namePath));

    internal string NameOf(ushort def, int paint)
        => _names.TryGetValue(def, out var n) ? $"{n.Name} | {n.Finishes.GetValueOrDefault(paint, paint.ToString())}" : $"{def} | {paint}";

    internal bool HasStatTrak(ushort def, int paint) => _statTrak.TryGetValue(def, out var paints) && paints.Contains(paint);

    internal double? WeaponUsd(ushort def, PaintCatalogEntry paint, int wear)
    {
        if (_single.TryGetValue((def, paint.PaintKit), out var line)) return line[wear];
        string group = _doc.CoreWeapons.Contains(def) ? "core" : "other";
        return (_doc.WeaponRules[group].TryGetValue(paint.Rarity, out var rule) || _doc.WeaponRules["other"].TryGetValue(paint.Rarity, out rule)
            || _doc.WeaponRules["core"].TryGetValue(paint.Rarity, out rule)) ? rule[wear] : null;
    }

    internal double? KnifeUsd(ushort def, int paint, int wear)
        => _single.TryGetValue((def, paint), out var line) ? line[wear]
            : _knifeFinish.TryGetValue(paint, out var finish) ? finish[wear] * _knifeFactor.GetValueOrDefault(def, 1.0) : null;

    internal double? GloveUsd(ushort def, int paint, int wear) => _single.TryGetValue((def, paint), out var line) ? line[wear] : null;

    internal double StatTrakFactor(string key) => _doc.StatTrakFactor.GetValueOrDefault(key, 1.5);

    internal double StickerUsd(string collection, StickerFinish finish)
        => _stickerCollection.TryGetValue((collection, finish), out double usd) ? usd : _doc.StickerFinishes.GetValueOrDefault(finish, 0.2);

    private static double?[] Wears(double?[] usd, string item)
        => usd.Length == 5 && usd.All(v => v is null or > 0) ? usd : throw new InvalidDataException($"{item}: usd needs five prices above 0 or null");

    private sealed class PriceDocument
    {
        public required ushort[] CoreWeapons { get; init; }
        public required Dictionary<string, Dictionary<CosmeticRarity, double?[]>> WeaponRules { get; init; }
        public required Dictionary<string, double> StatTrakFactor { get; init; }
        public required KnifeModelPrice[] KnifeModels { get; init; }
        public required KnifeFinishPrice[] KnifeFinishes { get; init; }
        public required ItemPrice[] Gloves { get; init; }
        public required AgentPrice[] Agents { get; init; }
        public required Dictionary<StickerFinish, double> StickerFinishes { get; init; }
        public required StickerPrice[] StickerCollections { get; init; }
        public required ItemPrice[] KnifeOverrides { get; init; }
        public required ItemPrice[] WeaponOverrides { get; init; }
    }

    private sealed record ItemPrice(string Item, ushort Def, int Paint, double?[] Usd);
    private sealed record KnifeModelPrice(ushort Def, string Name, double Factor);
    private sealed record KnifeFinishPrice(string Finish, int[] Paints, double?[] Usd);
    private sealed record AgentPrice(ushort Def, string Name, double Usd);
    private sealed record StickerPrice(string Collection, StickerFinish Finish, double Usd);
    private sealed record NameEntry(string Name, Dictionary<int, string> Finishes, int[] StatTrak);
}

internal static class SkinFile
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    internal static T Read<T>(string path)
    {
        using var stream = File.OpenRead(path);
        return JsonSerializer.Deserialize<T>(stream, Options) ?? throw new InvalidDataException($"{Path.GetFileName(path)} is empty");
    }
}
