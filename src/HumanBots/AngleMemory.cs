using System.Numerics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HumanBots;

// Where enemies usually appear, seen from a place on the map. Learned from real first contacts of bots, never from the
// positions of enemies nobody saw. No game API in this file, so it can be tested offline.
public sealed class AngleSpot
{
    [JsonPropertyName("x")] public float X { get; set; }
    [JsonPropertyName("y")] public float Y { get; set; }
    [JsonPropertyName("z")] public float Z { get; set; }
    [JsonPropertyName("id")] public int Id { get; set; }    // stays the same while the average moves
    [JsonPropertyName("n")] public float Seen { get; set; } // contacts, old ones fade

    [JsonIgnore] public Vector3 Pos => new(X, Y, Z);
}

// A place somebody stood at when he met an enemy.
public sealed class AngleCell
{
    [JsonPropertyName("x")] public float X { get; set; }
    [JsonPropertyName("y")] public float Y { get; set; }
    [JsonPropertyName("z")] public float Z { get; set; }
    [JsonPropertyName("used")] public float Used { get; set; } // how common it is to stand here
    [JsonPropertyName("spots")] public List<AngleSpot> Spots { get; set; } = new();

    [JsonIgnore] public Vector3 Pos => new(X, Y, Z);
}

public readonly record struct CellKey(int X, int Y, int Z, bool Ct);

// Share = how much of all contacts from here came from there, 0..1.
public readonly record struct KnownAngle(Vector3 Pos, float Share, int Id);

public sealed class AngleMemory
{
    public const float CellSize = 192f, CellHeight = 112f;
    public const float SameSpot = 170f;
    private const int MaxSpots = 8, MaxCells = 1500;
    private const float MaxCount = 60f;

    private readonly Dictionary<CellKey, AngleCell> _cells = new();
    public bool Changed { get; private set; }
    public int Cells => _cells.Count;
    public int Contacts { get; private set; }

    public static CellKey KeyOf(Vector3 p, bool ct) =>
        new((int)MathF.Floor(p.X / CellSize), (int)MathF.Floor(p.Y / CellSize), (int)MathF.Floor(p.Z / CellHeight), ct);

    public void Learn(Vector3 viewer, bool viewerCt, Vector3 enemy)
    {
        var key = KeyOf(viewer, viewerCt);
        if (!_cells.TryGetValue(key, out var cell))
        {
            if (_cells.Count >= MaxCells) Forget();
            _cells[key] = cell = new AngleCell { X = viewer.X, Y = viewer.Y, Z = viewer.Z };
        }
        cell.Used += 1f;
        // The ratio between common and unusual places has to stay.
        if (cell.Used > MaxCount) foreach (var (k, c) in _cells) if (k.Ct == viewerCt) c.Used *= 0.5f;
        Contacts++;
        Changed = true;

        var spot = cell.Spots.Where(s => Vector3.Distance(s.Pos, enemy) < SameSpot).MinBy(s => Vector3.Distance(s.Pos, enemy));
        if (spot == null)
        {
            if (cell.Spots.Count >= MaxSpots) cell.Spots.Remove(cell.Spots.MinBy(s => s.Seen)!);
            cell.Spots.Add(new AngleSpot { X = enemy.X, Y = enemy.Y, Z = enemy.Z, Seen = 1f, Id = SameCorner(key, enemy) ?? IdOf(enemy) });
            return;
        }
        float f = 1f / MathF.Min(spot.Seen + 1f, 8f);
        spot.X += (enemy.X - spot.X) * f;
        spot.Y += (enemy.Y - spot.Y) * f;
        spot.Z += (enemy.Z - spot.Z) * f;
        spot.Seen += 1f;
        // Habits change: a full cell forgets a little of everything.
        if (spot.Seen > MaxCount) foreach (var s in cell.Spots) s.Seen *= 0.5f;
    }

    // The id this corner already has in a neighbouring place.
    private int? SameCorner(CellKey key, Vector3 enemy)
    {
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
                if (_cells.TryGetValue(key with { X = key.X + dx, Y = key.Y + dy }, out var cell)
                    && cell.Spots.Find(s => Vector3.Distance(s.Pos, enemy) < SameSpot) is { } spot) return spot.Id;
        return null;
    }

    // Full: everything fades and the weakest tenth goes. Places learned now then start stronger than the old ones.
    private void Forget()
    {
        foreach (var c in _cells.Values)
        {
            c.Used *= 0.5f;
            foreach (var s in c.Spots) s.Seen *= 0.5f;
        }
        foreach (var key in _cells.OrderBy(c => c.Value.Used).Take(MaxCells / 10).Select(c => c.Key).ToList()) _cells.Remove(key);
    }

    // Common angles from this place, most common first. Neighbouring places count less, because the view differs.
    public List<KnownAngle> From(Vector3 viewer, bool ct)
    {
        var found = new List<(Vector3 Pos, float Weight, int Id, float Top)>();
        var mid = KeyOf(viewer, ct);
        for (int dx = -1; dx <= 1; dx++)
            for (int dy = -1; dy <= 1; dy++)
            {
                if (!_cells.TryGetValue(mid with { X = mid.X + dx, Y = mid.Y + dy }, out var cell)) continue;
                float near = MathF.Max(0f, 1f - Vector3.Distance(cell.Pos, viewer) / (CellSize * 1.6f));
                if (near <= 0f) continue;
                foreach (var s in cell.Spots)
                {
                    float w = s.Seen * near;
                    int same = found.FindIndex(k => Vector3.Distance(k.Pos, s.Pos) < SameSpot);
                    if (same < 0) { found.Add((s.Pos, w, s.Id, w)); continue; }
                    var f = found[same];
                    found[same] = (w > f.Top ? s.Pos : f.Pos, f.Weight + w, Math.Min(f.Id, s.Id), MathF.Max(w, f.Top));
                }
            }
        float sum = found.Sum(s => s.Weight);
        // One single contact proves nothing: the unknown rest stays in the total.
        return found.Select(s => new KnownAngle(s.Pos, s.Weight / (sum + 1.5f), s.Id))
            .OrderByDescending(s => s.Share).ToList();
    }

    // Other places of the same side that watch the same area. Somebody really stood there, so they can be reached.
    public IEnumerable<AngleCell> Watching(Vector3 target, bool ct, Vector3 around, float minDist, float maxDist)
    {
        foreach (var (key, cell) in _cells)
        {
            if (key.Ct != ct) continue;
            float d = Vector3.Distance(cell.Pos, around);
            if (d < minDist || d > maxDist || MathF.Abs(cell.Z - around.Z) > 200f) continue;
            if (cell.Spots.Any(s => Vector3.Distance(s.Pos, target) < SameSpot * 1.6f)) yield return cell;
        }
    }

    // How common it is for this side to stand here, 0..1 compared with the most common place nearby.
    public float Usual(Vector3 pos, bool ct)
    {
        float here = 0f, top = 0f;
        foreach (var (key, cell) in _cells)
        {
            if (key.Ct != ct) continue;
            float d = Vector3.Distance(cell.Pos, pos);
            if (d > 900f) continue;
            top = MathF.Max(top, cell.Used);
            if (d < CellSize) here = MathF.Max(here, cell.Used);
        }
        return top <= 0f ? 0f : here / top;
    }

    // First id of a corner. Written into the file, so a bot knows it today and tomorrow.
    public static int IdOf(Vector3 p) => HashCode.Combine2((int)MathF.Round(p.X / 200f), (int)MathF.Round(p.Y / 200f), (int)MathF.Round(p.Z / 160f));

    private static class HashCode
    {
        // Not System.HashCode: that one changes with every start.
        public static int Combine2(int a, int b, int c)
        {
            unchecked
            {
                uint h = 2166136261;
                foreach (int v in (ReadOnlySpan<int>)[a, b, c]) h = (h ^ (uint)v) * 16777619;
                h ^= h >> 15;
                h *= 2246822519;
                return (int)(h ^ (h >> 13));
            }
        }
    }

    // ---- file ----

    private sealed class Row
    {
        [JsonPropertyName("k")] public int[] Key { get; set; } = [];
        [JsonPropertyName("ct")] public bool Ct { get; set; }
        [JsonPropertyName("cell")] public AngleCell Cell { get; set; } = new();
    }

    public string ToJson() => Snapshot()();

    // A copy of this moment. The slow part, making the text, can run on another thread while the bots go on learning.
    public Func<string> Snapshot()
    {
        var rows = _cells.Select(c => new Row { Key = [c.Key.X, c.Key.Y, c.Key.Z], Ct = c.Key.Ct, Cell = Rounded(c.Value) }).ToList();
        return () => JsonSerializer.Serialize(rows);
    }

    // false = the file did not get written after all, so the next save tries again.
    public void MarkSaved(bool done = true) => Changed = !done;

    private static AngleCell Rounded(AngleCell c) => new()
    {
        X = MathF.Round(c.X), Y = MathF.Round(c.Y), Z = MathF.Round(c.Z), Used = MathF.Round(c.Used, 1),
        Spots = c.Spots.Select(s => new AngleSpot { X = MathF.Round(s.X), Y = MathF.Round(s.Y), Z = MathF.Round(s.Z), Id = s.Id, Seen = MathF.Round(s.Seen, 1) }).ToList()
    };

    // Adds to what is already known, so the shipped file and the own matches count together. Returns the number of places read.
    public int Load(string json)
    {
        int n = 0;
        foreach (var r in JsonSerializer.Deserialize<List<Row?>>(json) ?? [])
        {
            // A file edited by hand may contain nulls everywhere.
            if (r is not { Key.Length: 3, Cell.Spots: not null } || r.Cell.Spots.Count == 0 || !float.IsFinite(r.Cell.X + r.Cell.Y + r.Cell.Z)) continue;
            r.Cell.Spots.RemoveAll(s => s is null || !float.IsFinite(s.X + s.Y + s.Z) || s.Seen <= 0f);
            foreach (var s in r.Cell.Spots) if (s.Id == 0) s.Id = IdOf(s.Pos);
            _cells[new CellKey(r.Key[0], r.Key[1], r.Key[2], r.Ct)] = r.Cell;
            n++;
        }
        Changed = false;
        return n;
    }

    // Lightly seeds standard opening/hold angles from setups/<map>.json when a cell has no stronger match history yet,
    // for both CT holds (spot -> look) and T approaches (look -> spot), so neither side starts blind on a fresh install.
    public int SeedFromBook(SetupBook book)
    {
        int added = 0;
        foreach (var spot in book.Spots.Values)
        {
            if (spot.Look.Length == 0) continue;
            added += SeedCell(spot.Pos, ct: true, spot.Look);
            for (int i = 0; i < spot.Look.Length; i++)
                added += SeedCell(spot.Look[i], ct: false, [spot.Pos], weight: i == 0 ? 1.4f : 0.8f);
        }
        return added;

        int SeedCell(Vector3 viewer, bool ct, Vector3[] targets, float? weight = null)
        {
            var key = KeyOf(viewer, ct);
            if (_cells.TryGetValue(key, out var existing) && existing.Used >= 3f) return 0;
            if (!_cells.TryGetValue(key, out var cell))
            {
                if (_cells.Count >= MaxCells) return 0;
                _cells[key] = cell = new AngleCell { X = viewer.X, Y = viewer.Y, Z = viewer.Z, Used = 1.5f };
            }
            int count = 0;
            for (int i = 0; i < targets.Length && cell.Spots.Count < MaxSpots; i++)
            {
                var target = targets[i];
                if (Vector3.Distance(viewer, target) < 140f) continue;
                if (cell.Spots.Any(s => Vector3.Distance(s.Pos, target) < SameSpot)) continue;
                cell.Spots.Add(new AngleSpot { X = target.X, Y = target.Y, Z = target.Z, Seen = weight ?? (i == 0 ? 2.0f : 1.0f), Id = SameCorner(key, target) ?? IdOf(target) });
                count++;
            }
            return count;
        }
    }
}

// What one bot remembers about these opponents in this match. Forgotten at the end.
public sealed class MatchReads
{
    private readonly List<(Vector3 Pos, float Weight)> _met = new();   // where enemies were when he met them
    private readonly List<(Vector3 Pos, float Weight)> _burnt = new(); // where he was seen or shot, they expect him there
    private const float Near = 260f;
    private bool? _ct;

    // rate = Learning skill. A slow learner needs to die to the same angle more often.
    public void Met(Vector3 enemy, float rate, bool diedToIt) => Add(_met, enemy, rate * (diedToIt ? 1f : 0.45f));
    public void Burn(Vector3 own, float amount) => Add(_burnt, own, amount);

    public float Expects(Vector3 spot) => Sum(_met, spot);
    public float Burnt(Vector3 own) => Sum(_burnt, own);
    public IReadOnlyList<(Vector3 Pos, float Weight)> Seen => _met;

    // Old rounds matter less. After the side swap the places mean something else.
    public void NextRound(bool ct)
    {
        if (_ct is { } was && was != ct) { _met.Clear(); _burnt.Clear(); }
        _ct = ct;
        Fade(_met, 0.80f);
        Fade(_burnt, 0.65f);
    }

    private static void Fade(List<(Vector3 Pos, float Weight)> list, float keep)
    {
        for (int i = list.Count - 1; i >= 0; i--)
        {
            list[i] = (list[i].Pos, list[i].Weight * keep);
            if (list[i].Weight < 0.05f) list.RemoveAt(i);
        }
    }

    private static void Add(List<(Vector3 Pos, float Weight)> list, Vector3 pos, float weight)
    {
        if (weight <= 0f) return;
        int i = list.FindIndex(m => Vector3.Distance(m.Pos, pos) < Near * 0.6f);
        if (i >= 0) list[i] = (Vector3.Lerp(list[i].Pos, pos, 0.3f), MathF.Min(1f, list[i].Weight + weight));
        else if (list.Count < 24) list.Add((pos, MathF.Min(1f, weight)));
    }

    private static float Sum(List<(Vector3 Pos, float Weight)> list, Vector3 at)
    {
        float best = 0f;
        foreach (var (pos, w) in list) best = MathF.Max(best, w * MathF.Max(0f, 1f - Vector3.Distance(pos, at) / Near));
        return best;
    }
}
