using System.Globalization;
using BotRandomizer;

// Draws 10,000 players per rank and compares them with skin_ranks.json.
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
const int Players = 10_000;
int checks = 0, failed = 0;
void Check(bool ok, string what) { checks++; if (!ok) { failed++; Console.WriteLine($"FAIL {what}"); } }

string dir = AppContext.BaseDirectory;
var catalog = CosmeticCatalog.Load(Path.Combine(dir, "cosmetic_catalog.json"));
var charms = CharmPlacementCatalog.Load(Path.Combine(dir, "charm_placements.json"), catalog);
var ranks = RankTable.Load(Path.Combine(dir, "skin_ranks.json"));
var prices = PriceTable.Load(Path.Combine(dir, "skin_prices.json"), Path.Combine(dir, "skin_names.json"));
var wears = new WeaponWearAllocator();
var roller = new RankRoller(catalog, charms, ranks, prices, wears);
Check(!roller.UnknownPopular().Any(), "popular items unknown: " + string.Join(", ", roller.UnknownPopular()));

var weapons = catalog.Weapons.OrderBy(w => w.DefIndex).ToArray();
string GroupOf(string name) => ranks.WeaponGroups.FirstOrDefault(g => g.Value.Contains(name)).Key ?? "rare";
Check(ranks.WeaponGroups.Values.SelectMany(g => g).All(n => weapons.Any(w => w.DesignerName == n)), "a weapon group names an unknown weapon");
string Row(IEnumerable<double> v) => string.Join(" / ", v.Select(x => x.ToString(x is > 0 and < 1 ? "0.00" : "0.0")));

// The items of one player are not independent, so the number of players counts, not the number of items. Four standard errors.
bool Near(double got, double want, double n) => Math.Abs(got - want) <= 4 * Math.Sqrt(Math.Max(want * (100 - want), 5) / Math.Max(1, n)) + 0.05;
void Compare(string band, string what, double got, double want, double n) => Check(Near(got, want, n), $"{band} {what}: drawn {got:0.00} %, table {want:0.00} %, n={n:0}");

int richAll = 0, richBareAll = 0;
var trend = new List<(string Band, double Weapon50, double Weapon200, double Weapon1000, double Knife200, double Glove200, double Mean, double Median)>();
foreach (var band in ranks.Bands)
{
    var defaults = new Dictionary<string, (int Default, int All)> { ["core"] = default, ["secondary"] = default, ["rare"] = default };
    int none = 0, knives = 0, gloves = 0, both = 0, skins = 0, stickered = 0, eligible = 0, statTrak = 0, agents = 0, kits = 0, charmed = 0, rich = 0, richBare = 0;
    double[] wanted = new double[6], got = new double[6], coreGot = new double[6], knifeClass = new double[5], gloveClass = new double[5], wearClass = new double[5];
    var totals = new double[Players];
    double mainWeapons = 0, allWeapons = 0;
    for (int i = 0; i < Players; i++)
    {
        wears.Reset();
        var loadout = roller.Roll($"test|player {i}|0", band.MinElo, (byte)(2 + i % 2));
        double total = 0;
        int own = 0, coreRifles = 0;
        foreach (var weapon in weapons)
        {
            string group = GroupOf(weapon.DesignerName);
            var skin = roller.GetOrCreateWeapon(loadout, weapon.DefIndex);
            var d = defaults[group];
            defaults[group] = (d.Default + (skin is null ? 1 : 0), d.All + 1);
            int? ask = roller.WeaponClass(loadout.Profile!, weapon.DefIndex);
            Check((ask is null) == (skin is null), $"{weapon.DesignerName}: class and skin disagree");
            if (skin is null) continue;
            own++;
            skins++;
            int priceClass = RankRoller.ClassOf(skin.Usd, ranks.WeaponClassLimitsUsd);
            wanted[ask!.Value]++;
            got[priceClass]++;
            if (group == "core") { coreGot[priceClass]++; if (weapon.DesignerName is "weapon_ak47" or "weapon_m4a1" or "weapon_m4a1_silencer") coreRifles++; }
            if (skin.Stickers.Count > 0) stickered++;
            if (skin.Keychain is not null) charmed++;
            if (prices.HasStatTrak(weapon.DefIndex, skin.PaintKit)) eligible++;
            else if (skin.StatTrak is not null) Check(false, $"StatTrak {prices.NameOf(weapon.DefIndex, skin.PaintKit)} does not exist");
            if (skin.StatTrak is not null) statTrak++;
            var paint = weapon.Paints.First(p => p.PaintKit == skin.PaintKit);
            Check(skin.Wear >= paint.WearMin - 0.0011 && skin.Wear <= paint.WearMax + 0.0011, $"wear {skin.Wear} outside of {paint.WearMin} to {paint.WearMax}");
            Check(skin.Stickers.Count <= (paint.Legacy ? weapon.LegacyStickerSchemaCount : weapon.StickerSchemaCount), "too many stickers");
            wearClass[RankRoller.ClassOf(skin.Wear, [0.07, 0.15, 0.38, 0.45])]++;
            total += skin.Usd;
            allWeapons += skin.Usd;
            if (group != "rare") mainWeapons += skin.Usd;
        }
        if (loadout.Knife is { } k) { knives++; own++; total += k.Usd; knifeClass[RankRoller.ClassOf(k.Usd, ranks.KnifeClassLimitsUsd)]++; if (k.Usd >= 1000) { rich++; if (coreRifles == 0) richBare++; } }
        if (loadout.Glove is { } g) { gloves++; own++; total += g.Usd; gloveClass[RankRoller.ClassOf(g.Usd, ranks.KnifeClassLimitsUsd)]++; if (loadout.Knife is not null) both++; }
        if (own == 0) none++;
        if (loadout.AgentModel is not null) agents++;
        if (loadout.MusicKit != RankRoller.DefaultMusicKit) kits++;
        totals[i] = total;
    }
    double[] Percent(double[] v) => [.. v.Select(x => 100 * x / Math.Max(1, v.Sum()))];
    double Share(double part, double all) => 100 * part / Math.Max(1, all);
    double[] w = Percent(wanted), e = Percent(got), c = Percent(coreGot), kc = Percent(knifeClass), gc = Percent(gloveClass), wc = Percent(wearClass);
    Console.WriteLine($"\n== {band.Id}  (table in brackets)");
    Console.WriteLine($"no skins {Share(none, Players):0.0} ({band.NoSkins}) | default core {Share(defaults["core"].Default, defaults["core"].All):0.0} ({band.Default["core"]}), secondary {Share(defaults["secondary"].Default, defaults["secondary"].All):0.0} ({band.Default["secondary"]}), rare {Share(defaults["rare"].Default, defaults["rare"].All):0.0} ({band.Default["rare"]})");
    Console.WriteLine($"knife {Share(knives, Players):0.0} ({band.Knife}), gloves {Share(gloves, Players):0.0} ({band.Gloves}), glove owners with knife {Share(both, gloves):0}, StatTrak {Share(statTrak, eligible):0.0} ({band.StatTrak}), stickers {Share(stickered, skins):0.0} ({band.Stickers}), charm {Share(charmed, skins):0.0} ({band.Charm}), agent {Share(agents, Players):0.0} ({band.Agent}), music kit {Share(kits, Players):0.0} ({band.MusicKit})");
    Console.WriteLine($"weapon price asked {Row(w)}  ({Row(band.WeaponPrice)})\n             given {Row(e)}   core only {Row(c)}");
    Console.WriteLine($"knife price {Row(kc)}  ({Row(band.KnifePrice)})\nglove price {Row(gc)}  ({Row(band.GlovePrice)})\nwear FN..BS {Row(wc)}");
    Array.Sort(totals);
    richAll += rich;
    richBareAll += richBare;
    Console.WriteLine($"all {weapons.Length} weapons, knife, gloves: average ${totals.Average():0} (weapons outside of core and secondary not counted: ${(mainWeapons + totals.Sum() - allWeapons) / Players:0}), median ${totals[Players / 2]:0}, top 1 % ${totals[Players * 99 / 100]:0}; knife over $1000: {rich}, of them without AK and M4 skin {richBare}");

    Compare(band.Id, "no skins", Share(none, Players), band.NoSkins, Players);
    foreach (var (group, d) in defaults) Compare(band.Id, $"default {group}", Share(d.Default, d.All), band.Default[group], Players);
    Compare(band.Id, "knife", Share(knives, Players), band.Knife, Players);
    Compare(band.Id, "gloves", Share(gloves, Players), band.Gloves, Players);
    Compare(band.Id, "StatTrak", Share(statTrak, eligible), band.StatTrak, Players);
    Compare(band.Id, "stickers", Share(stickered, skins), band.Stickers, Players);
    Compare(band.Id, "charm", Share(charmed, skins), band.Charm, Players);
    Compare(band.Id, "agent", Share(agents, Players), band.Agent, Players);
    Compare(band.Id, "music kit", Share(kits, Players), band.MusicKit, Players);
    double Norm(double[] v, int i) => 100 * v[i] / v.Sum();
    for (int i = 0; i < 6; i++) Compare(band.Id, $"weapon class {i}", w[i], Norm(band.WeaponPrice, i), Players * (1 - band.Default["core"] / 100));
    for (int i = 0; i < 5; i++) Compare(band.Id, $"knife class {i}", kc[i], Norm(band.KnifePrice, i), knives);
    for (int i = 0; i < 5; i++) Compare(band.Id, $"glove class {i}", gc[i], Norm(band.GlovePrice, i), gloves);
    Check(Share(both, gloves) > 65, $"{band.Id}: most glove owners should have a knife, got {Share(both, gloves):0} %");
    Check(e[4] + e[5] > 0 && kc[3] > 0, $"{band.Id}: no expensive items at all");
    double all = Players * (double)weapons.Length;
    trend.Add((band.Id, 100 * (got[3] + got[4] + got[5]) / all, 100 * (got[4] + got[5]) / all, 100 * got[5] / all, Share(knifeClass[3] + knifeClass[4], Players), Share(gloveClass[3] + gloveClass[4], Players), totals.Average(), totals[Players / 2]));
}

Console.WriteLine("\nband      weapons >=50  >=200  >=1000 | knife >=200 | gloves >=200 | average $ | median $   (share of all slots or players, percent)");
foreach (var t in trend) Console.WriteLine($"{t.Band,-9} {t.Weapon50,10:0.00} {t.Weapon200,7:0.000} {t.Weapon1000,7:0.0000} | {t.Knife200,10:0.0} | {t.Glove200,11:0.0} | {t.Mean,9:0} | {t.Median,7:0}");
for (int i = 1; i < trend.Count; i++)
{
    var (a, b) = (trend[i - 1], trend[i]);
    Check(b.Weapon50 > a.Weapon50 && b.Weapon200 > a.Weapon200 && b.Weapon1000 > a.Weapon1000 && b.Knife200 > a.Knife200 && b.Glove200 > a.Glove200 && b.Mean > a.Mean && b.Median > a.Median, $"the expensive share does not rise from {a.Band} to {b.Band}");
}
Console.WriteLine($"knife over $1000 without AK and M4 skin: {richBareAll} of {richAll}");
Check(richBareAll > 0 && richBareAll < richAll * 0.05, "a rich knife with default rifles must be rare but possible");
Check(trend[0].Weapon1000 > 0 && trend[0].Weapon200 > 0 && trend[0].Knife200 > 0, "the lowest rank has no expensive tail");

// The same name gives the same inventory: in a new roller, in another order, and it grows with the rank.
string Text(BotCosmeticLoadout l, RankRoller r, bool backwards)
{
    foreach (var weapon in backwards ? weapons.Reverse() : weapons) r.GetOrCreateWeapon(l, weapon.DefIndex);
    return $"{l.Knife}|{l.Glove}|{l.AgentModel}|{l.MusicKit}|" + string.Join(";", l.Weapons.OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value?.PaintKit}:{x.Value?.Usd}:{x.Value?.StatTrak}:{string.Join(",", x.Value?.Stickers.Select(s => s.DefIndex) ?? [])}:{x.Value?.Keychain}"));
}
var other = new RankRoller(catalog, charms, ranks, prices, new WeaponWearAllocator());
int richer = 0, poorer = 0, changedSeed = 0;
for (int i = 0; i < 200; i++)
{
    string name = $"0|Bot {i}|0";
    string first = Text(roller.Roll(name, 15000, 3), roller, false);
    Check(first == Text(other.Roll(name, 15000, 3), other, true), $"{name} is not repeatable");
    if (first != Text(roller.Roll($"1|Bot {i}|0", 15000, 3), roller, false)) changedSeed++;
    double Total(int elo) { var l = roller.Roll(name, elo, 3); return weapons.Sum(w => roller.GetOrCreateWeapon(l, w.DefIndex)?.Usd ?? 0) + (l.Knife?.Usd ?? 0) + (l.Glove?.Usd ?? 0); }
    if (Total(25000) >= Total(5000)) richer++; else poorer++;
    var t = roller.Roll(name, 15000, 2);
    var ct = roller.Roll(name, 15000, 3);
    Check(t.Knife == ct.Knife && t.Glove == ct.Glove, $"{name} changes knife or gloves with the side");
}
Check(changedSeed > 180, "another seed must give other inventories");
Check(richer > 190, $"the same player at a higher rank must own more: {richer} richer, {poorer} poorer");
// Pinned value: a change of the generator would silently give every bot new skins.
Check(Math.Abs(Draw.Uniform("0|Bot 1|0|wealth") - PinnedWealth) < 1e-12, $"Draw.Uniform changed: {Draw.Uniform("0|Bot 1|0|wealth"):R}");
foreach (double p in new[] { 0.001, 0.02, 0.2, 0.5, 0.9, 0.999 }) Check(Math.Abs(Draw.Cdf(Draw.Quantile(p)) - p) < 1e-6, $"normal distribution at {p}");

foreach (var (rank, elo, band) in new[] { ("p5k", 5000, "5-10k"), ("c_s2", 3000, "<5k"), ("P25K", 25000, "25k+"), ("c_ge", 26000, "25k+"), ("pro", 32000, "pro"), ("17250", 17250, "15-20k") })
    Check(ranks.TryGetElo(rank, out int value) && value == elo && ranks.BandOf(value).Id == band, $"rank {rank}");
Check(!ranks.TryGetElo("off", out _) && !ranks.TryGetElo("", out _), "unknown ranks must be refused");

// Random mode is still the original: everybody has a knife, gloves and a skin on every weapon.
var original = new CosmeticRoller(catalog, charms, new Random(1));
for (int i = 0; i < 50; i++)
{
    original.ResetMap();
    var l = original.RollLoadout(2);
    Check(l.Profile is null && l.Knife is not null && l.Glove is not null && l.AgentModel is not null && weapons.All(w => original.GetOrCreateWeapon(l, w.DefIndex) is { StatTrak: null }), "random mode");
}

Console.WriteLine($"\n{checks - failed}/{checks} checks passed");
return failed == 0 ? 0 : 1;

partial class Program { private const double PinnedWealth = 0.6378509827173189; }
