using System.Globalization;
using System.Numerics;
using System.Text.Json;

namespace HumanBots;

// Default setups of the CTs, attacks of the Ts and the grenades that belong to them. The data is in setups/<map>.json.
// No game API in this file, so the rules can be tested offline.

public enum NavMode { None, Stage, Go, Tether, Spot, Post, Throw }

// Somebody who runs all the time and gets nowhere: up and down in front of a ledge he cannot climb, or between two goals.
public sealed class LoopWatch
{
    public const int Length = 50;                      // samples, ten per second
    public const float MinPath = 300f, MaxBox = 130f;  // that far within 5 seconds, but never out of a small box

    private readonly Vector3[] _at = new Vector3[Length];
    private int _count, _next;

    public void Clear() => _count = _next = 0;

    // True = he has been running on the spot for 5 seconds. Then the watch starts again.
    public bool Add(Vector3 pos)
    {
        if (_count > 0 && Vector3.Distance(_at[(_next + Length - 1) % Length], pos) > 90f) Clear(); // new round or teleport
        _at[_next] = pos;
        _next = (_next + 1) % Length;
        if (_count < Length) _count++;
        if (_count < Length) return false;
        float path = 0f;
        Vector3 min = pos, max = pos, last = _at[_next];
        for (int i = 0; i < Length; i++)
        {
            var p = _at[(_next + i) % Length];
            path += MathF.Sqrt((p.X - last.X) * (p.X - last.X) + (p.Y - last.Y) * (p.Y - last.Y));
            (min, max, last) = (Vector3.Min(min, p), Vector3.Max(max, p), p);
        }
        if (path < MinPath || max.X - min.X > MaxBox || max.Y - min.Y > MaxBox) return false;
        Clear();
        return true;
    }
}

public sealed record HoldSpot(string Id, string Zone, Vector3 Pos, Vector3[] Look, string Kind, int Min);

// slots: most important first. With fewer players the last ones stay empty.
public sealed record CtSetup(string Id, string Kind, float[] W, string[][] Slots)
{
    public string Site => Kind switch { "stack_a" => "A", "stack_b" => "B", _ => "" };
}

// A place for a grenade, not a lineup: the plugin looks for a lineup that lands there.
public sealed record NadeTarget(string Id, string Type, Vector3 Target, float Radius, string Zone, string When, float From, float To, float[] W, bool Need);

public sealed record Strat(string Id, string Site, string Kind, float[] W, Vector3[][] Stage, float GoFrom, float GoTo, NadeTarget[] Nades, Vector3[] Hold);

// One recorded throw of the grenade plugin. Stand = where the player has to be.
public sealed record Lineup(string Id, string Type, Vector3 Stand, Vector3 Direction, Vector3 Landing);

public sealed record Holder(int Slot, int Elo, string Role, string Home, float Aggression, bool Ego, Vector3 Pos);
public readonly record struct Post(int Slot, HoldSpot Spot, HoldSpot[] Others);
public readonly record struct Thrower(int Slot, Vector3 Pos, Vector3 Next, int Free, string Zone, float UtilitySkill = 0.5f, string Role = "", int Elo = 15000);
public readonly record struct ThrowJob(int Slot, Lineup Lineup, NadeTarget Target);

public sealed class SetupBook
{
    public string Map { get; private init; } = "";
    public IReadOnlyDictionary<string, HoldSpot> Spots { get; private init; } = new Dictionary<string, HoldSpot>();
    public IReadOnlyList<CtSetup> Ct { get; private init; } = [];
    public IReadOnlyList<NadeTarget> CtNades { get; private init; } = [];
    public IReadOnlyList<Strat> T { get; private init; } = [];

    private static readonly string[] NadeTypes = ["smoke", "molotov", "flash", "he"];

    // Bad entries are left out and named in problems. A file without one usable setup or strategy still loads.
    public static SetupBook Parse(string json, List<string> problems)
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var root = doc.RootElement;
        var spots = new Dictionary<string, HoldSpot>(StringComparer.Ordinal);
        if (root.TryGetProperty("spots", out var s))
            foreach (var p in s.EnumerateObject())
                Try($"spot {p.Name}", () => spots.Add(p.Name, new HoldSpot(p.Name, Zone(Text(p.Value, "zone")), Point(p.Value.GetProperty("pos")), Points(p.Value, "look"), Text(p.Value, "kind"),
                    p.Value.TryGetProperty("min", out var min) ? min.GetInt32() : 0)));
        var ct = new List<CtSetup>();
        foreach (var e in Items(root, "ct"))
            Try("ct setup", () =>
            {
                var slots = e.GetProperty("slots").EnumerateArray().Select(a => a.EnumerateArray().Select(x => x.GetString()!).Where(spots.ContainsKey).Distinct().ToArray()).ToArray();
                if (slots.Length == 0 || slots.Any(x => x.Length == 0)) throw new FormatException($"{Text(e, "id")}: a slot has no known spot");
                ct.Add(new CtSetup(Text(e, "id"), Text(e, "kind"), Weights(e), slots));
            });
        var ctNades = new List<NadeTarget>();
        foreach (var e in Items(root, "ct_nades")) Try("ct grenade", () => ctNades.Add(Nade(e)));
        var t = new List<Strat>();
        foreach (var e in Items(root, "t"))
            Try("t strategy", () =>
            {
                var go = e.GetProperty("go").EnumerateArray().Select(x => x.GetSingle()).ToArray();
                var nades = new List<NadeTarget>();
                foreach (var n in Items(e, "nades")) Try($"grenade of {Text(e, "id")}", () => nades.Add(Nade(n)));
                string site = Text(e, "site");
                if (site is not ("A" or "B" or "")) throw new FormatException($"{Text(e, "id")}: site {site}");
                t.Add(new Strat(Text(e, "id"), site, Text(e, "kind"), Weights(e), Items(e, "stage").Select(g => g.EnumerateArray().Select(Point).ToArray()).Where(g => g.Length > 0).ToArray(),
                    go[0], go[1], nades.ToArray(), Points(e, "hold")));
            });
        return new SetupBook { Map = Text(root, "map"), Spots = spots, Ct = ct, CtNades = ctNades, T = t };

        void Try(string what, Action read)
        {
            try { read(); }
            catch (Exception ex) when (ex is KeyNotFoundException or InvalidOperationException or FormatException or IndexOutOfRangeException or ArgumentException)
            { problems.Add($"{what}: {ex.Message}"); }
        }
    }

    private static NadeTarget Nade(JsonElement e)
    {
        string type = Text(e, "type");
        if (!NadeTypes.Contains(type)) throw new FormatException($"grenade type {type}");
        var target = Point(e.GetProperty("target"));
        float[] at = e.TryGetProperty("at", out var a) ? a.EnumerateArray().Select(x => x.GetSingle()).ToArray() : [0f, 0f];
        return new NadeTarget(Text(e, "id", $"{type}_{(int)target.X}_{(int)target.Y}"), type, target, e.TryGetProperty("radius", out var r) ? r.GetSingle() : 250f,
            Text(e, "zone", ""), Text(e, "when", ""), at[0], at[1], e.TryGetProperty("w", out _) ? Weights(e) : [1f, 1f, 1f, 1f], e.TryGetProperty("need", out var need) && need.GetBoolean());
    }

    private static IEnumerable<JsonElement> Items(JsonElement e, string name) => e.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : [];
    private static string Text(JsonElement e, string name, string? fallback = null) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : fallback ?? throw new FormatException($"{name} is missing");
    private static string Zone(string z) => z is "A" or "M" or "B" ? z : throw new FormatException($"zone {z}");
    private static Vector3 Point(JsonElement e) => new(e[0].GetSingle(), e[1].GetSingle(), e[2].GetSingle());
    private static Vector3[] Points(JsonElement e, string name) => Items(e, name).Select(Point).ToArray();
    private static float[] Weights(JsonElement e)
    {
        var w = e.GetProperty("w").EnumerateArray().Select(x => MathF.Max(0f, x.GetSingle())).ToArray();
        return w.Length == 4 ? w : throw new FormatException("w needs 4 numbers");
    }

    // The most specific file wins: airport_alpine also fits airport_alpine_v10.
    public static string? KeyFor(string map, IEnumerable<string> keys) =>
        keys.Where(k => map.StartsWith(k, StringComparison.OrdinalIgnoreCase)).OrderByDescending(k => k.Length).FirstOrDefault();

    // Spots of a site, e.g. for somebody who rotates.
    public IEnumerable<HoldSpot> In(string zone, int elo) => Spots.Values.Where(s => s.Zone == zone && s.Min <= elo);

    // Lineups from the files of the grenade plugin. The recorded point is the grenade leaving the hand.
    public static List<Lineup> ParseLineups(string json, string map)
    {
        var list = new List<Lineup>();
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        foreach (var e in doc.RootElement.EnumerateArray())
        {
            if (!e.TryGetProperty("mapName", out var m) || !string.Equals(m.GetString(), map, StringComparison.OrdinalIgnoreCase)) continue;
            // Lineups with a remark are decoys or belong to one side at the start of the round.
            if (e.TryGetProperty("description", out var d) && d.ValueKind == JsonValueKind.String && d.GetString()!.Contains("decoy", StringComparison.OrdinalIgnoreCase)) continue;
            var hand = Xyz(e.GetProperty("projectilePosition"));
            string type = e.GetProperty("grenadeType").GetString()!.ToLowerInvariant();
            var (fly, land) = (Xyz(e.GetProperty("projectileVelocity")), Xyz(e.GetProperty("landingPosition")));
            if (fly.LengthSquared() < 1f) continue; // no direction
            // A molotov bursts in the air after two seconds, without any fire.
            if (type == "molotov" && AirTime(hand, fly, land) > 2.2f) continue;
            list.Add(new Lineup(e.GetProperty("id").GetString()!, type, hand with { Z = hand.Z - 64f }, fly, land));
        }
        return list;
        // Grenades fall with 40 percent of the normal gravity (320). Bounces only make it longer.
        static float AirTime(Vector3 hand, Vector3 fly, Vector3 land) => (fly.Z + MathF.Sqrt(MathF.Max(0f, fly.Z * fly.Z + 640f * (hand.Z - land.Z)))) / 320f;
        static Vector3 Xyz(JsonElement v) => new(v.GetProperty("x").GetSingle(), v.GetProperty("y").GetSingle(), v.GetProperty("z").GetSingle());
    }
}

public static class SetupRules
{
    private static readonly int[] Centre = [5000, 13000, 22000, 32000]; // middle of low, mid, high and pro

    // Weight of one Elo: no jump between 17k and 18k.
    public static float At(float[] w, int elo)
    {
        if (elo <= Centre[0]) return w[0];
        for (int i = 1; i < 4; i++)
            if (elo <= Centre[i]) return w[i - 1] + (w[i] - w[i - 1]) * (elo - Centre[i - 1]) / (Centre[i] - Centre[i - 1]);
        return w[3];
    }

    private static float Line(int elo, params (int Elo, float Value)[] points)
    {
        if (elo <= points[0].Elo) return points[0].Value;
        for (int i = 1; i < points.Length; i++)
            if (elo <= points[i].Elo) return points[i - 1].Value + (points[i].Value - points[i - 1].Value) * (elo - points[i - 1].Elo) / (points[i].Elo - points[i - 1].Elo);
        return points[^1].Value;
    }

    // Chance that a CT really goes to his place. From 10k on the default setup is a habit.
    public static float Discipline(int elo) => Line(elo, (3000, 0.60f), (5000, 0.72f), (10000, 0.94f), (15000, 0.97f), (20000, 0.99f), (25000, 1f));

    // From here on a team does not leave a site empty at the start of the round.
    public const int KeepsSites = 9000;

    // Share of the planned grenades of an attack that are really thrown.
    // Measured in matchmaking demos: people throw about as much at 7k (6 per team and round) as at 22k (7 to 8). What gets better is the place and the moment.
    public static float UtilityUse(int elo) => Line(elo, (3000, 0.35f), (5000, 0.45f), (10000, 0.65f), (15000, 0.80f), (20000, 0.88f), (25000, 0.94f), (32000, 0.98f));

    // Grenades of the CTs in the first 20 seconds, planned. Measured: 4.0 below 9k, 4.9 from 9k to 18k, 5.0 above. Some never fly because of a fight or no money.
    public static float OpeningNades(int elo) => Line(elo, (3000, 4.0f), (5000, 4.5f), (13000, 6.0f), (22000, 6.2f), (32000, 6.5f));

    // Chance of every single one, so that the sum fits. The weights of the file decide which ones are common.
    public static float[] OpeningChances(IReadOnlyList<NadeTarget> nades, int elo)
    {
        var w = nades.Select(n => At(n.W, elo)).ToArray();
        var p = new float[w.Length];
        float want = MathF.Min(OpeningNades(elo), 0.9f * w.Count(x => x > 0f));
        // Three rounds are enough: what the common ones cannot take goes to the others.
        for (int round = 0; round < 3; round++)
        {
            float open = 0f;
            for (int i = 0; i < w.Length; i++) if (p[i] < 0.95f) open += w[i];
            float missing = want - p.Sum();
            if (open <= 0f || missing < 0.01f) break;
            for (int i = 0; i < w.Length; i++) if (p[i] < 0.95f) p[i] = MathF.Min(0.95f, p[i] + w[i] / open * missing);
        }
        return p;
    }

    // How many planned grenades one player throws before the fight.
    public static int NadesPerPlayer(int elo) => elo < 13000 ? 2 : 3;

    // Seconds until he takes another place of his area without a reason. Beginners stay where they are.
    public static (float From, float To) StayTime(int elo) => elo < 9000 ? (45f, 90f) : elo < 18000 ? (30f, 60f) : (20f, 45f);

    public static string TacticOf(string kind) => kind switch
    {
        "aggro" => "Aggro_Info", "stack_a" or "stack_b" => "Gamble_Stack", "passive" => "Passive_Retake", "anti_eco" => "Anti_Eco_Long",
        "rush" => "Aggro_Rush", "exec" => "Fast_Exec", "split" => "Split_Mid", "contact" => "Slow_Contact", "fake" => "Fake_Hit", "lurk" => "Lurk_Split", "late" => "Late_Exec",
        "default" => "Default", _ => ""
    };

    public static string[] CtKindsOf(string tactic, string site) => tactic switch
    {
        "Gamble_Stack" => [site == "B" ? "stack_b" : "stack_a"],
        "Aggro_Info" or "Double_Aggro" => ["aggro"],
        "Passive_Retake" or "Heavy_Anchor" => ["passive"],
        "Anti_Eco_Long" => ["anti_eco"],
        _ => ["default"]
    };

    // Attacks that only work when somebody called them.
    public static bool NeedsCall(string kind) => kind is "exec" or "split" or "fake" or "late" or "lurk";

    public static T? Pick<T>(IEnumerable<T> all, Func<T, float> weight, Random rng) where T : class
    {
        var list = all.Select(x => (x, w: MathF.Max(0f, weight(x)))).Where(x => x.w > 0f).ToList();
        float r = rng.NextSingle() * list.Sum(x => x.w);
        foreach (var (x, w) in list) if ((r -= w) <= 0f) return x;
        return list.Count > 0 ? list[^1].x : null;
    }

    private static float RoleScale(int elo) => elo switch { < 11000 => .75f, >= 29000 => 1.1f, _ => 1f };

    public static float OpeningWait(string role, int elo, bool carrier) =>
        (carrier ? 1.2f : role switch { "support" => 1.4f, "lurker" => 3.2f, "entry" => 0f, _ => .55f }) * RoleScale(elo);

    public static float PostBonus(string role, int elo) => role == "anchor" ? 9f * RoleScale(elo) : 0f;

    private static float ThrowRoleCost(string role, int elo) =>
        (role switch { "support" => -110f, "entry" => 110f, "lurker" => 60f, _ => 0f }) * RoleScale(elo);

    public static bool AllowGamble(double money, bool pistol, int elo, double roll)
    {
        if (pistol || money >= 3200) return false;
        double chance = elo switch { < 11000 => .05, < 16000 => .08, < 22000 => .10, _ => .12 };
        return roll < chance;
    }

    public static bool IsGamble(string kind) => kind is "stack_a" or "stack_b";

    public static CtSetup? PickSetup(SetupBook book, int elo, Func<CtSetup, bool> fits, Random rng) => Pick(book.Ct.Where(fits), s => At(s.W, elo), rng);
    public static Strat? PickStrat(SetupBook book, int elo, Func<Strat, bool> fits, Random rng) => Pick(book.T.Where(fits), s => At(s.W, elo), rng);

    // A team that waited for its chance has its grenades left. People have a smoke at every fourth hit, with the plain shares it was every seventh.
    public static Strat? PickAfterDefault(SetupBook book, int elo, string site, Random rng) =>
        Pick(book.T.Where(s => s.Site == site && s.Kind is "exec" or "contact" or "split"), s => At(s.W, elo) * (s.Kind == "contact" ? 0.5f : 1f), rng);

    // Within 52 units of the point the throw is exactly the known one. HumanNades also accepts up to 110 units, but then the grenade
    // leaves the hand of the bot where he really stands. Exact points are often next to a wall, or a teammate stands there.
    public const float ThrowRadius = 48f, ThrowRadiusStuck = 84f, ThrowRadiusLoop = 104f;

    // He runs on the spot. Close to his place he stops where he is, from further away he gives it up.
    public static bool CloseEnough(NavMode mode, float dist) => mode switch
    {
        NavMode.Throw => dist <= ThrowRadiusLoop,
        NavMode.Post or NavMode.Spot => dist <= 200f,
        _ => false
    };

    // Is he where he should be? Somebody who already stands there may drift a little, and who cannot get closer throws from where he is.
    public static bool Arrived(NavMode mode, float dist, float stopAt, bool holding, float noProgress) => mode switch
    {
        NavMode.Post => dist <= stopAt + (holding ? 60f : 0f),
        NavMode.Throw => dist <= stopAt || dist <= ThrowRadiusStuck && (holding || noProgress > 1f),
        _ => dist <= stopAt
    };

    // Who stands where. Everybody tends to his own site for the whole match, AWPs take the long lines, brave players the forward places.
    public static List<Post> Assign(SetupBook book, CtSetup setup, IReadOnlyList<Holder> team, Random rng)
    {
        int n = Math.Min(team.Count, setup.Slots.Length);
        if (n == 0) return [];
        var spots = setup.Slots.Take(n).Select(s => s.Select(id => book.Spots[id]).ToArray()).ToArray();
        // More players than slots does not happen in 5v5. The rest plays on his own.
        var players = team.Take(n).ToArray();
        var score = new float[n, n];
        for (int p = 0; p < n; p++)
            for (int s = 0; s < n; s++) score[p, s] = Fit(players[p], spots[s]) + rng.NextSingle() * 0.5f;
        int[] best = [], order = Enumerable.Range(0, n).ToArray();
        float top = float.MinValue;
        Permute(0);

        var posts = new List<Post>();
        // The better players choose first.
        foreach (int p in Enumerable.Range(0, n).OrderByDescending(p => players[p].Elo))
        {
            var options = spots[best[p]];
            var free = options.Where(o => posts.All(x => Vector3.Distance(x.Spot.Pos, o.Pos) > 110f)).ToArray();
            var allowed = free.Where(o => o.Min <= players[p].Elo).ToArray();
            if (allowed.Length == 0) allowed = free.Length > 0 ? free : options;
            float decay = Line(players[p].Elo, (5000, 0.35f), (15000, 0.6f), (25000, 0.85f)); // beginners always take the first place that comes to mind
            var rank = allowed.Select((o, i) => (o, i)).ToDictionary(x => x.o, x => x.i);
            var spot = Pick(allowed, o => MathF.Pow(decay, rank[o]), rng)!;
            posts.Add(new Post(players[p].Slot, spot, options.Where(o => o != spot && o.Min <= players[p].Elo).ToArray()));
        }
        return posts;

        void Permute(int k)
        {
            if (k == n)
            {
                float sum = 0f;
                for (int p = 0; p < n; p++) sum += score[p, order[p]];
                if (sum > top) (top, best) = (sum, (int[])order.Clone());
                return;
            }
            for (int i = k; i < n; i++)
            {
                (order[k], order[i]) = (order[i], order[k]);
                Permute(k + 1);
                (order[k], order[i]) = (order[i], order[k]);
            }
        }
    }

    private static float Fit(Holder h, HoldSpot[] options)
    {
        var o = options[0];
        float f = h.Home.Length > 0 && h.Home == o.Zone ? 1.6f : 0f;
        if (options.Any(x => x.Kind == "awp")) f += h.Role == "awper" ? 1.5f : -0.2f;
        if (o.Kind == "aggressive") f += h.Aggression / 25f;
        if (o.Kind is "anchor" or "passive") f += h.Role is "support" or "anchor" ? 0.6f : -h.Aggression / 50f;
        return f;
    }

    // Who leaves his place this round. Teams that know what they are doing never leave a site to nobody.
    public static HashSet<int> Wanderers(IReadOnlyList<Post> posts, IReadOnlyList<Holder> team, Random rng)
    {
        var away = new HashSet<int>();
        foreach (var p in posts)
        {
            var h = team.First(x => x.Slot == p.Slot);
            if (rng.NextDouble() >= Discipline(h.Elo) * (h.Ego ? 0.85f : 1f)) away.Add(p.Slot);
        }
        if (team.Count == 0 || team.Average(h => h.Elo) < KeepsSites) return away;
        foreach (string site in new[] { "A", "B" })
        {
            var here = posts.Where(p => p.Spot.Zone == site).ToList();
            if (here.Count > 0 && here.All(p => away.Contains(p.Slot))) away.Remove(here[0].Slot);
        }
        return away;
    }

    // The site that nobody holds any more, and who goes there: the middle first, then a site with two players.
    public static (int Slot, string Site)? Gap(IReadOnlyList<(int Slot, string Zone, Vector3 Pos)> holders, Func<string, Vector3?> centre)
    {
        foreach (string site in new[] { "A", "B" })
        {
            if (holders.Any(h => h.Zone == site) || centre(site) is not { } c) continue;
            var spare = holders.Where(h => h.Slot >= 0 && (h.Zone == "M" || h.Zone is "A" or "B" && holders.Count(o => o.Zone == h.Zone) >= 2))
                .OrderBy(h => h.Zone == "M" ? 0 : 1).ThenBy(h => Vector3.Distance(h.Pos, c)).ToList();
            if (spare.Count > 0) return (spare[0].Slot, site);
        }
        return null;
    }

    // The next place in the same area. With enemies close the one further away from them.
    public static HoldSpot? Next(IEnumerable<HoldSpot> options, Vector3 pos, IReadOnlyCollection<Vector3> taken, Vector3? enemy, Random rng) =>
        Pick(options.Where(o => Vector3.Distance(o.Pos, pos) is > 120f and < 1300f && taken.All(t => Vector3.Distance(t, o.Pos) > 110f)),
            o => (1.2f - Vector3.Distance(o.Pos, pos) / 1300f) * (enemy is { } e && Vector3.Distance(o.Pos, e) < Vector3.Distance(pos, e) ? 0.15f : 1f), rng);

    // Groups of an attack, filled in turn. The bomb goes with the first group, behind somebody else.
    public static Dictionary<int, Vector3> Stage(Strat strat, IReadOnlyList<(int Slot, bool Bomb)> team, Random rng)
    {
        var result = new Dictionary<int, Vector3>();
        if (strat.Stage.Length == 0) return result;
        var order = team.OrderBy(t => t.Bomb ? 0 : 1).ThenBy(_ => rng.Next()).ToList();
        var used = new int[strat.Stage.Length];
        for (int i = 0; i < order.Count; i++)
        {
            int g = i % strat.Stage.Length;
            var points = strat.Stage[g];
            result[order[i].Slot] = points[used[g]++ % points.Length];
        }
        return result;
    }

    public const float RunSpeed = 215f;  // with a rifle, a little less than the maximum
    public const float Detour = 1.3f;    // way on foot against the straight line

    public static float WalkTime(Vector3 from, Vector3 to) => Vector3.Distance(from, to) * Detour / RunSpeed;

    // Finds a lineup and somebody who can throw it. seconds = time until the grenade has to fly.
    // reach = longest way (units) somebody walks extra. avoid = place the throw may not be made from (the own team is not there yet).
    public static List<ThrowJob> PlanThrows(IReadOnlyList<Lineup> lineups, IEnumerable<NadeTarget> targets, IReadOnlyList<Thrower> team, float seconds, float reach,
        Vector3? avoid, float avoidRadius, ISet<string> broken, IReadOnlySet<(int Slot, string Type)>? spent = null,
        IReadOnlySet<(int Slot, string Type)>? missing = null)
    {
        var jobs = new List<ThrowJob>();
        var free = team.ToDictionary(t => t.Slot, t => t.Free);
        var used = new HashSet<string>();
        foreach (var target in targets.OrderBy(t => t.Need ? 0 : 1).ThenBy(t => t.Type == "smoke" ? 0 : 1))
        {
            ThrowJob? best = null;
            float cost = float.MaxValue;
            foreach (var l in lineups)
            {
                if (l.Type != target.Type || used.Contains(l.Id) || broken.Contains(l.Id)) continue;
                float off = Vector3.Distance(l.Landing, target.Target);
                if (off > target.Radius || avoid is { } no && Vector3.Distance(l.Stand, no) < avoidRadius) continue;
                foreach (var t in team)
                {
                    if (missing?.Contains((t.Slot, target.Type)) == true) continue; // he does not have one
                    // A player who throws twice does it from about the same place.
                    var last = jobs.FindLast(j => j.Slot == t.Slot);
                    var from = last.Lineup?.Stand ?? t.Pos;
                    // One of each kind, but two flashes.
                    if (target.Type != "flash" && (spent?.Contains((t.Slot, target.Type)) == true || jobs.Any(j => j.Slot == t.Slot && j.Target.Type == target.Type))) continue;
                    if (free[t.Slot] <= 0 || last.Lineup != null && Vector3.Distance(from, l.Stand) > 350f) continue;
                    if (WalkTime(from, l.Stand) > seconds) continue;
                    float extra = Vector3.Distance(from, l.Stand) + Vector3.Distance(l.Stand, t.Next) - Vector3.Distance(from, t.Next);
                    if (extra > reach) continue;
                    // High-Utility bots ("smoke nerds" / supports) are preferred for planned smokes & execute utility.
                    float utilPref = (0.5f - t.UtilitySkill) * 450f + ThrowRoleCost(t.Role, t.Elo);
                    float c = extra + off * 1.5f + utilPref + (target.Zone.Length > 0 && t.Zone.Length > 0 && t.Zone != target.Zone ? 600f : 0f);
                    if (c < cost) (cost, best) = (c, new ThrowJob(t.Slot, l, target));
                }
            }
            if (best is not { } job) continue;
            jobs.Add(job);
            used.Add(job.Lineup.Id);
            free[job.Slot]--;
        }
        return jobs;
    }

    public static string Describe(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{(int)v.X} {(int)v.Y} {(int)v.Z}");
}
