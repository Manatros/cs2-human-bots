using System.Numerics;

namespace HumanBots;

// Who knows what about the living enemies. No game API in this file, so the rules can be tested offline.
// First hand: what a player saw or heard himself. Everything else needs the radar or a call.

// SeenPos and SeenAt keep the last sighting when a newer sound replaces Pos.
public readonly record struct Belief(Vector3 Pos, float At, bool Seen, Vector3 SeenPos = default, float SeenAt = -99f);

// LearnedAt = when this player got it. An old sighting can be fresh news.
public readonly record struct Known(int Enemy, Belief Belief, float LearnedAt, bool FirstHand);

public readonly record struct TeamPlayer(int Slot, bool IsCt, CommsProfile Comms);

// From = game time from which the user can act on it.
public readonly record struct Shared(int User, int Enemy, float From);

public sealed class TeamKnowledge(Random rng)
{
    public const float Memory = 6f;     // seconds until a contact is worth nothing any more
    public const float ContactGap = 3f; // longer without a sign of him = a new contact with new dice
    private const float SightBeatsSound = 1f; // a rough sound never replaces a sighting this fresh

    private struct Track
    {
        public int Id;
        public float Start, Last;
    }

    private sealed class Contact
    {
        public required bool EnemyCt;
        public Track Any, Seen;
        public Belief Sight; // the latest sighting of the whole team = the dot on the radar
    }

    private readonly record struct Die(int Contact, bool Ok, float From);
    private readonly record struct Told(Belief Belief, float From);

    private readonly Dictionary<int, Contact> _contacts = new();
    private readonly Dictionary<(int Owner, int Enemy), Belief> _own = new();
    private readonly Dictionary<(int User, int Enemy), Told> _told = new();
    private readonly Dictionary<(int User, int Enemy), Die> _radar = new();
    private readonly Dictionary<(int User, int Enemy), Die> _heed = new();
    private int _ids;

    // Test numbers for the log.
    public int Contacts { get; private set; }
    public int RadarRolls { get; private set; }
    public int RadarNoticed { get; private set; }
    public int CallRolls { get; private set; }
    public int CallsHeeded { get; private set; }

    public void Clear()
    {
        _contacts.Clear();
        _own.Clear();
        _told.Clear();
        _radar.Clear();
        _heed.Clear();
    }

    public void Witness(int owner, int enemy, bool enemyCt, Vector3 pos, float at, bool seen)
    {
        if (!_contacts.TryGetValue(enemy, out var c)) _contacts[enemy] = c = new Contact { EnemyCt = enemyCt };
        if (Touch(ref c.Any, at)) Contacts++;
        if (seen)
        {
            Touch(ref c.Seen, at);
            c.Sight = new Belief(pos, at, true, pos, at);
            _own[(owner, enemy)] = c.Sight;
            return;
        }
        bool known = _own.TryGetValue((owner, enemy), out var b);
        if (known && (b.At > at || at - b.SeenAt < SightBeatsSound)) return;
        _own[(owner, enemy)] = known ? b with { Pos = pos, At = at, Seen = false } : new Belief(pos, at, false);
    }

    // The radar: one roll per contact and player. Returns the ones who notice the dot this time.
    public List<Shared> Look(float now, IReadOnlyList<TeamPlayer> players)
    {
        var fresh = new List<Shared>();
        foreach (var (enemy, c) in _contacts)
        {
            if (c.Seen.Id == 0 || now - c.Seen.Last > ContactGap) continue;
            foreach (var p in players)
            {
                if (p.IsCt == c.EnemyCt || _radar.TryGetValue((p.Slot, enemy), out var die) && die.Contact == c.Seen.Id) continue;
                bool ok = rng.NextDouble() < p.Comms.Radar;
                float from = c.Seen.Start + p.Comms.Delay;
                _radar[(p.Slot, enemy)] = new Die(c.Seen.Id, ok, from);
                RadarRolls++;
                if (!ok) continue;
                RadarNoticed++;
                fresh.Add(new Shared(p.Slot, enemy, from));
            }
        }
        return fresh;
    }

    // A call that really went out. enemy -1 = everything the speaker saw or heard himself.
    // passOn: he also repeats what he only knows from others ("rotate, they are B").
    // One roll per call and listener, kept for the whole contact: whoever ignores the first call about it ignores the next one as well.
    public List<Shared> Called(int speaker, bool speakerCt, int enemy, float now, IReadOnlyList<TeamPlayer> players, bool passOn = false, IReadOnlyDictionary<int, Belief>? selected = null)
    {
        var told = new List<Shared>();
        var listening = new Dictionary<int, bool>(); // "three B" is one call, not three
        foreach (var k in KnownTo(speaker, speakerCt, now).ToList())
        {
            if (enemy >= 0 && k.Enemy != enemy) continue;
            var evidence = k.Belief;
            if (!passOn && (!_own.TryGetValue((speaker, k.Enemy), out evidence) || now - evidence.At > Memory)) continue;
            if (selected != null && (!selected.TryGetValue(k.Enemy, out var saved) || saved != evidence)) continue;
            var contact = _contacts[k.Enemy].Any;
            foreach (var p in players)
            {
                if (p.IsCt != speakerCt || p.Slot == speaker) continue;
                var key = (p.Slot, k.Enemy);
                if (!_heed.TryGetValue(key, out var die) || die.Contact != contact.Id)
                {
                    if (!listening.TryGetValue(p.Slot, out bool ok))
                    {
                        listening[p.Slot] = ok = rng.NextDouble() < p.Comms.Heed;
                        CallRolls++;
                        if (ok) CallsHeeded++;
                    }
                    _heed[key] = die = new Die(contact.Id, ok, contact.Start + p.Comms.Delay);
                }
                if (!die.Ok) continue;
                float from = MathF.Max(now, die.From);
                _told[key] = new Told(evidence, from);
                told.Add(new Shared(p.Slot, k.Enemy, from));
            }
        }
        return told;
    }

    public Belief? Delivered(Shared s) =>
        _told.TryGetValue((s.User, s.Enemy), out var t) && t.From == s.From ? t.Belief : null;

    // What he saw or heard himself, without the radar and the calls.
    public Belief? Own(int user, int enemy) => _own.TryGetValue((user, enemy), out var b) ? b : null;

    // Something else gave it away, e.g. the place where a teammate fell.
    public void Tell(int user, int enemy, bool enemyCt, Vector3 pos, float at, float from)
    {
        if (!_contacts.TryGetValue(enemy, out var c)) _contacts[enemy] = c = new Contact { EnemyCt = enemyCt };
        Touch(ref c.Any, at);
        if (_told.TryGetValue((user, enemy), out var old) && old.Belief.SeenAt > at - SightBeatsSound) return;
        _told[(user, enemy)] = new Told(new Belief(pos, at, false), from);
    }

    // Everything this player can use right now, one entry per enemy.
    public IEnumerable<Known> KnownTo(int user, bool isCt, float now)
    {
        foreach (var (enemy, c) in _contacts)
        {
            if (c.EnemyCt == isCt) continue;
            Known? best = null;
            if (_own.TryGetValue((user, enemy), out var own) && now - own.At <= Memory) best = new Known(enemy, own, own.At, true);
            if (_radar.TryGetValue((user, enemy), out var die) && die.Ok && die.Contact == c.Seen.Id && now >= die.From && now - c.Sight.At <= Memory)
                best = Merge(best, new Known(enemy, c.Sight, MathF.Max(c.Sight.At, die.From), false));
            if (_told.TryGetValue((user, enemy), out var told) && now >= told.From && now - told.Belief.At <= Memory)
                best = Merge(best, new Known(enemy, told.Belief, told.From, false));
            if (best is { } b) yield return b;
        }
    }

    // The newest position counts, and the last sighting is kept beside it.
    private static Known Merge(Known? a, Known b)
    {
        if (a is not { } x) return b;
        var (newer, older) = b.Belief.At > x.Belief.At ? (b, x) : (x, b);
        var belief = older.Belief.SeenAt > newer.Belief.SeenAt
            ? newer.Belief with { SeenPos = older.Belief.SeenPos, SeenAt = older.Belief.SeenAt } : newer.Belief;
        return new Known(x.Enemy, belief, MathF.Max(x.LearnedAt, b.LearnedAt), newer.FirstHand);
    }

    // The kill feed ends every search for him.
    public void Forget(int enemy)
    {
        _contacts.Remove(enemy);
        foreach (var key in _own.Keys.Where(k => k.Enemy == enemy).ToList()) _own.Remove(key);
        foreach (var key in _told.Keys.Where(k => k.Enemy == enemy).ToList()) _told.Remove(key);
        foreach (var key in _radar.Keys.Where(k => k.Enemy == enemy).ToList()) _radar.Remove(key);
        foreach (var key in _heed.Keys.Where(k => k.Enemy == enemy).ToList()) _heed.Remove(key);
    }

    // Disconnect: forget everything about this slot both as enemy and as observer.
    public void ForgetSlot(int slot)
    {
        Forget(slot);
        foreach (var key in _own.Keys.Where(k => k.Owner == slot).ToList()) _own.Remove(key);
        foreach (var key in _told.Keys.Where(k => k.User == slot).ToList()) _told.Remove(key);
        foreach (var key in _radar.Keys.Where(k => k.User == slot).ToList()) _radar.Remove(key);
        foreach (var key in _heed.Keys.Where(k => k.User == slot).ToList()) _heed.Remove(key);
    }

    public void KeepOnly(IReadOnlySet<int> living)
    {
        foreach (int enemy in _contacts.Keys.Where(e => !living.Contains(e)).ToList()) Forget(enemy);
    }

    // True = a new contact begins.
    private bool Touch(ref Track track, float at)
    {
        bool fresh = track.Id == 0 || at - track.Last > ContactGap;
        if (fresh) (track.Id, track.Start) = (++_ids, at);
        track.Last = MathF.Max(track.Last, at);
        return fresh;
    }
}
