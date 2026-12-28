using System.Numerics;

namespace HumanBots;

internal readonly record struct NavLink(int Target, Vector3 Portal);
internal readonly record struct Observation(int Enemy, Vector3 Point, float Time, Vector3 Velocity)
{
    internal Observation See(int enemy, Vector3 point, float now)
    {
        float dt = now - Time;
        if (enemy == Enemy && dt is >= 0 and < 0.075f) return this;
        var velocity = enemy == Enemy && dt is >= 0.075f and <= 0.35f ? (point - Point) / dt : default;
        if (velocity.LengthSquared() > 250 * 250) velocity = Vector3.Normalize(velocity) * 250;
        return new(enemy, point, now, velocity);
    }
}

internal sealed class NavGraph
{
    private sealed record Area(int Id, Vector3 Min, Vector3 Max, NavLink[] Links);
    private readonly Dictionary<int, Area> _areas = new();
    private readonly Dictionary<(int, int), List<Area>> _cells = new();
    private static int Cell(float x) => (int)MathF.Floor(x / 256);
    internal int Count => _areas.Count;
    internal IEnumerable<Vector3> Centers() => _areas.Values.Select(a => (a.Min + a.Max) / 2);
    private int _entries;

    internal void Add(int id, Vector3[] points, NavLink[] links)
    {
        Vector3 min = points[0], max = min;
        foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        var a = new Area(id, min, max, links);
        _areas.Add(id, a);
        for (int x = Cell(min.X - 20); x <= Cell(max.X + 20); x++)
        for (int y = Cell(min.Y - 20); y <= Cell(max.Y + 20); y++)
        {
            if (++_entries > 500000) throw new InvalidDataException();
            if (!_cells.TryGetValue((x,y), out var list)) _cells[(x,y)] = list = new();
            list.Add(a);
        }
    }

    internal (int From, int To)? Takeoff(Vector3 pos, float yaw)
    {
        if (Nearest(pos) is not { } area) return null;
        float best = float.MaxValue;
        int target = -1;
        foreach (var link in area.Links)
        {
            if (!_areas.ContainsKey(link.Target)) continue;
            var delta = link.Portal - pos;
            float angle = MathF.Abs(MathF.IEEERemainder(MathF.Atan2(delta.Y, delta.X) * 180 / MathF.PI - yaw, 360));
            float cost = angle * 2 + delta.Length();
            if (angle < 65 && cost < best) { best = cost; target = link.Target; }
        }
        return target >= 0 ? (area.Id, target) : null;
    }

    // The area he stands in goes on higher up, right next to him.
    internal bool Climbs(Vector3 pos)
    {
        if (Nearest(pos) is not { } area) return false;
        foreach (var link in area.Links)
            if (_areas.TryGetValue(link.Target, out var to) && to.Min.Z - pos.Z is > 18f and < 68f
                && Distance(pos, to) < 48f) return true;
        return false;
    }

    private static float Distance(Vector3 p, Area a) =>
        new Vector2(p.X - Math.Clamp(p.X, a.Min.X, a.Max.X), p.Y - Math.Clamp(p.Y, a.Min.Y, a.Max.Y)).Length();

    private Area? Nearest(Vector3 p)
    {
        if (!_cells.TryGetValue((Cell(p.X), Cell(p.Y)), out var list)) return null;
        float best = 20 * 20;
        Area? found = null;
        foreach (var a in list)
        {
            float d = Vector3.DistanceSquared(p, Vector3.Clamp(p, a.Min, a.Max));
            if (d < best) { found = a; best = d; }
        }
        return found;
    }

    // How far everything is on foot from the place somebody was at. Shared by all bots that believe the same.
    // Via = where he enters the area, Before = the area he comes from.
    internal sealed class Field
    {
        internal readonly record struct Step(int Id, int Before, Vector3 Via, float Cost);
        internal readonly Dictionary<int, Step> Steps = new();
        internal readonly List<Step> Portals = new(); // every edge he can cross. A hall has many doors, so one entry per area is not enough
        internal Vector3 From;
        internal float Limit;                         // up to here every way is known
    }

    internal const float RunSpeed = 250f, Usual = 225f; // with the knife out, and what people really average

    // Dijkstra over the directed links, up to limit units or count areas.
    internal Field? Walk(Vector3 from, float limit, int count = 500)
    {
        if (Nearest(from) is not { } start) return null;
        var field = new Field { From = from, Limit = limit };
        var queue = new PriorityQueue<Field.Step, float>();
        queue.Enqueue(new(start.Id, -1, from, 0f), 0f);
        while (queue.TryDequeue(out var here, out _))
        {
            if (!field.Steps.TryAdd(here.Id, here)) continue;
            if (field.Steps.Count >= count) { field.Limit = here.Cost; break; }
            foreach (var link in _areas[here.Id].Links)
            {
                if (link.Target == here.Before || !_areas.TryGetValue(link.Target, out var to) ||
                    MathF.Abs(link.Portal.Z - Math.Clamp(link.Portal.Z, to.Min.Z, to.Max.Z)) > 48) continue;
                float cost = here.Cost + Vector3.Distance(here.Via, link.Portal);
                if (cost > limit) continue;
                var step = new Field.Step(link.Target, here.Id, link.Portal, cost);
                field.Portals.Add(step);
                if (!field.Steps.ContainsKey(link.Target)) queue.Enqueue(step, cost);
            }
        }
        return field;
    }

    // Units on foot to this place. null = nobody knows (no nav there, or further than the field reaches).
    internal float? CostTo(Field field, Vector3 place) =>
        Nearest(place) is { } area && field.Steps.TryGetValue(area.Id, out var s) ? s.Cost + Vector3.Distance(s.Via, place) : null;

    // Can he be there by now, or within the next moment? Unknown counts as yes.
    internal bool Reaches(Field field, Vector3 place, float age)
    {
        float most = RunSpeed * (MathF.Max(0f, age) + Lead) + 60f;
        return CostTo(field, place) is { } cost ? cost <= most : most > field.Limit || Nearest(place) == null;
    }

    internal const float Lead = 0.8f; // the crosshair waits this long before he can come out

    // The next opening he can come out of: on the ways he can have taken since then, the first place that is in sight from here.
    // velocity = how he ran when he was seen last, default = nobody saw it. inSight is asked at most 12 times.
    internal Vector3? Emerge(Field field, Vector3 own, Vector3 velocity, float age, Func<Vector3, bool> inSight)
    {
        float speed = new Vector2(velocity.X, velocity.Y).Length();
        bool ran = speed > 60f;
        float went = MathF.Max(0f, age) * (ran ? MathF.Min(RunSpeed, speed) : Usual), most = RunSpeed * (MathF.Max(0f, age) + Lead) + 60f;
        Span<(float Score, int Index)> best = stackalloc (float, int)[8];
        int n = 0;
        for (int i = 0; i < field.Portals.Count; i++)
        {
            var s = field.Portals[i];
            if (s.Cost > most || s.Cost < 48f || Vector3.DistanceSquared(s.Via, own) < 140f * 140f) continue;
            // Where he should be about now comes first. In the direction he ran, if somebody saw that.
            float score = MathF.Abs(s.Cost - went - 60f);
            if (ran)
            {
                var way = s.Via - field.From;
                float off = MathF.Abs(MathF.IEEERemainder((MathF.Atan2(way.Y, way.X) - MathF.Atan2(velocity.Y, velocity.X)) * 180f / MathF.PI, 360f));
                score += off * MathF.Max(0.6f, 4f - 2f * age); // the longer ago, the more turns he can have taken
            }
            if (n == best.Length && score >= best[n - 1].Score) continue;
            int k = n < best.Length ? n++ : n - 1;
            while (k > 0 && best[k - 1].Score > score) { best[k] = best[k - 1]; k--; }
            best[k] = (score, i);
        }
        for (int i = 0; i < n; i++)
        {
            var s = field.Portals[best[i].Index];
            if (!inSight(s.Via)) continue;
            // Back along his way to the corner itself. Behind it he would be in sight already.
            for (int back = 0; back < 4 && s.Before >= 0 && field.Steps[s.Before] is { Before: >= 0 } b && Vector3.DistanceSquared(b.Via, own) >= 140f * 140f && inSight(b.Via); back++) s = b;
            return s.Via;
        }
        return null;
    }

    internal static float Horizon(int elo) => elo switch { < 9000 => 0, < 15000 => 0.8f, < 22000 => 1.5f, _ => 2.1f };

    private record struct Visit(int Id, Vector3 Via, float Cost, bool Done);

    // Dijkstra over directed links, bounded both in scratch space and in nodes examined.
    // The returned portal must still pass the live door and observer traces.
    internal Vector3? Predict(Observation seen, float now, int elo)
    {
        float age = now - seen.Time;
        if (age <= 0 || age > Horizon(elo) || seen.Velocity.LengthSquared() < 25 * 25 ||
            Nearest(seen.Point) is not { } start) return null;
        float limit = age * seen.Velocity.Length() + 40;
        var expected = seen.Point + seen.Velocity * age;
        Span<Visit> queue = stackalloc Visit[48];
        queue[0] = new(start.Id, seen.Point, 0, false);
        int count = 1;
        float best = Vector3.DistanceSquared(expected, seen.Point);
        Vector3? pick = null;
        while (true)
        {
            int next = -1;
            for (int i = 0; i < count; i++)
                if (!queue[i].Done && (next < 0 || queue[i].Cost < queue[next].Cost)) next = i;
            if (next < 0) break;
            queue[next].Done = true;
            var here = queue[next];
            if (next != 0)
            {
                float score = Vector3.DistanceSquared(expected, here.Via);
                if (score < best) { best = score; pick = here.Via; }
            }
            foreach (var link in _areas[here.Id].Links)
            {
                if (!_areas.TryGetValue(link.Target, out var to) ||
                    MathF.Abs(link.Portal.Z - Math.Clamp(link.Portal.Z, to.Min.Z, to.Max.Z)) > 48) continue;
                float cost = here.Cost + Vector3.Distance(here.Via, link.Portal);
                if (cost > limit) continue;
                int j = 0;
                while (j < count && queue[j].Id != link.Target) j++;
                if (j == count)
                {
                    if (count == queue.Length) continue;
                    count++;
                }
                else if (queue[j].Done || queue[j].Cost <= cost) continue;
                queue[j] = new(link.Target, link.Portal, cost, false);
            }
        }
        return pick;
    }

    internal Vector3? Opening(Vector3 pos, float yaw, float cone)
    {
        if (Nearest(pos) is not { } start) return null;
        Vector3? result = null;
        foreach (var link in start.Links)
        {
            var diff = link.Portal - pos;
            if (!_areas.ContainsKey(link.Target) || diff.LengthSquared() < 96 * 96 || MathF.Abs(diff.Z) > 48) continue;
            float error = MathF.Abs(MathF.IEEERemainder(MathF.Atan2(diff.Y, diff.X) * 180 / MathF.PI - yaw, 360));
            if (error <= cone) { cone = error; result = link.Portal; }
        }
        return result;
    }
}
