namespace HumanBots;

public enum DialogueTier { Low, Mid, High, Pro }
public enum Mood { Calm, Hyped, Annoyed, Tilted }

[Flags]
public enum Persona
{
    None = 0, Team = 1, Ego = 2, Igl = 4, Baiter = 8, Hero = 16, Forcer = 32, Entry = 64, Awper = 128,
    Rifler = 256, Lurker = 512, Support = 1024, Aggressive = 2048, Defensive = 4096
}

public static class Personas
{
    // Maps a personality to the tags used by the packs. Works for custom personalities too.
    public static Persona From(string id, string role, string style, string temperament, bool isEgo)
    {
        var tags = isEgo ? Persona.Ego : Persona.Team;
        if (id == "igl_captain" || id.StartsWith("igl", StringComparison.OrdinalIgnoreCase)) tags |= Persona.Igl;
        tags |= temperament switch
        {
            "baiter" => Persona.Baiter,
            "solo" => Persona.Hero,
            "tilt" => Persona.Forcer,
            _ => Persona.None
        };
        tags |= role switch
        {
            "entry" => Persona.Entry,
            "awper" => Persona.Awper,
            "rifler" => Persona.Rifler,
            "lurker" => Persona.Lurker,
            "support" => Persona.Support,
            _ => Persona.None
        };
        if (style.Equals("aggressive", StringComparison.OrdinalIgnoreCase)) tags |= Persona.Aggressive;
        if (style.Equals("defensive", StringComparison.OrdinalIgnoreCase)) tags |= Persona.Defensive;
        return tags;
    }
}

// Bounded influence of the mood on real behaviour, on the 0..100 scale of the plugin. Always 0 for pro.
public readonly record struct MoodModifiers(float Aggression, float Teamwork, float EcoDiscipline)
{
    public const float Limit = 8f;
}

// Moods and relations for one match. Pure logic, no game access. Players are addressed by slot.
public sealed class SocialState
{
    private sealed class Player
    {
        public float Anger, Hype;
        public float Resilience = 1f;
        public float AngerCap = 100f;
        public float Gain = 1f, Cool = 1f, Relief = 1f; // rank, see TemperRules.cs
        public DialogueTier Tier = DialogueTier.Mid;
        public int LossStreak, DryStreak, MatchKills, MatchDeaths;
        public bool KilledThisRound;
    }

    private sealed class Relation
    {
        public float Grudge;   // from -> to only
        public float Buddies;  // written in both directions
        public float Rival;    // written in both directions
        public int Kills;      // from killed to
        public bool HadGrudge;
    }

    public const float AnnoyedAt = 28f, TiltedAt = 62f, HypedAt = 30f;
    public const float RelationAt = 30f;

    public TemperLog Causes { get; } = new(); // why somebody is angry

    private readonly Dictionary<int, Player> _players = new();
    private readonly Dictionary<(int From, int To), Relation> _relations = new();
    private readonly List<(int From, int To)> _scratch = new();

    public void Reset() { _players.Clear(); _relations.Clear(); Causes.Reset(); }

    // A player left or was replaced: nobody inherits moods or grudges.
    public void Forget(int id)
    {
        _players.Remove(id);
        Causes.Forget(id);
        _scratch.Clear();
        foreach (var key in _relations.Keys)
            if (key.From == id || key.To == id) _scratch.Add(key);
        foreach (var key in _scratch) _relations.Remove(key);
    }

    // Personality decides how fast somebody boils over. Pros never get annoyed; igl and rock anchor never tilt.
    public void Configure(int id, DialogueTier tier, Persona tags, bool composed, TemperProfile? temper = null)
    {
        var p = Get(id);
        p.Tier = tier;
        float r = tier switch { DialogueTier.Low => 0.85f, DialogueTier.Mid => 1.0f, DialogueTier.High => 1.25f, _ => 2.5f };
        if ((tags & Persona.Ego) != 0) r *= 0.8f;
        if ((tags & Persona.Forcer) != 0) r *= 0.75f;
        if (composed || (tags & Persona.Igl) != 0) r *= 1.8f;
        p.Resilience = r;
        (p.Gain, p.Cool, p.Relief) = temper is { } t ? (t.Gain, t.Decay, TemperRules.WinRelief) : (1f, 1f, 1f);
        p.AngerCap = tier == DialogueTier.Pro ? AnnoyedAt - 2f
                   : composed || (tags & Persona.Igl) != 0 ? TiltedAt - 4f
                   : 100f;
        p.Anger = Math.Min(p.Anger, p.AngerCap);
    }

    public Mood MoodOf(int id)
    {
        if (!_players.TryGetValue(id, out var p)) return Mood.Calm;
        if (p.Anger >= TiltedAt) return Mood.Tilted;
        if (p.Anger >= AnnoyedAt) return Mood.Annoyed;
        return p.Hype >= HypedAt ? Mood.Hyped : Mood.Calm;
    }

    public float AngerOf(int id) => _players.TryGetValue(id, out var p) ? p.Anger : 0f;

    public MoodModifiers ModifiersOf(int id)
    {
        if (!_players.TryGetValue(id, out var p) || p.Tier == DialogueTier.Pro) return default;
        return MoodOf(id) switch
        {
            Mood.Hyped => new MoodModifiers(4f, 2f, 0f),
            Mood.Annoyed => new MoodModifiers(3f, -4f, -3f),
            Mood.Tilted => new MoodModifiers(MoodModifiers.Limit, -MoodModifiers.Limit, -MoodModifiers.Limit),
            _ => default
        };
    }

    // ---- relations ----

    public bool HasGrudge(int a, int b) => _relations.TryGetValue((a, b), out var r) && r.Grudge >= RelationAt;
    public bool AreBuddies(int a, int b) => _relations.TryGetValue((a, b), out var r) && r.Buddies >= RelationAt;
    public bool AreRivals(int a, int e) => _relations.TryGetValue((a, e), out var r) && r.Rival >= RelationAt;
    public int KillsOn(int killer, int victim) => _relations.TryGetValue((killer, victim), out var r) ? r.Kills : 0;

    // True when a had a real grudge against b that has cooled down since.
    public bool CanMakeUp(int a, int b) =>
        _relations.TryGetValue((a, b), out var r) && r.HadGrudge && r.Grudge < RelationAt * 0.7f;

    // ---- events ----

    public void Kill(int killer, int victim)
    {
        var k = Get(killer);
        k.MatchKills++;
        k.KilledThisRound = true;
        k.Hype = Clamp(k.Hype + 5f);
        Calm(k, 2f);
        var there = Rel(killer, victim);
        there.Kills++;
        int total = there.Kills + KillsOn(victim, killer);
        if (there.Kills >= 3 || total >= 4) AddRival(killer, victim, 32f);
    }

    public void Death(int victim, bool embarrassing)
    {
        var p = Get(victim);
        p.MatchDeaths++;
        if (p.MatchDeaths - p.MatchKills >= 3) Causes.Note(TemperCause.BadGame, victim);
        Anger(p, p.MatchKills == 0 && p.MatchDeaths >= 3 ? 6f : 3f);
        if (embarrassing) Anger(p, 16f);
        p.Hype *= 0.85f;
    }

    public void Whiff(int id) { Anger(Get(id), 12f); Causes.Note(TemperCause.Whiff, id); }
    public void CallIgnored(int caller, int by) { Anger(Get(caller), 10f); AddGrudge(caller, by, 14f); Causes.Note(TemperCause.IgnoredCall, caller, by); }
    public void TeamDamaged(int victim, int by) { Anger(Get(victim), 8f); AddGrudge(victim, by, 16f); Causes.Note(TemperCause.TeamHit, victim, by); }
    public void TeamFlashed(int victim, int by) { Anger(Get(victim), 6f); AddGrudge(victim, by, 12f); Causes.Note(TemperCause.TeamFlash, victim, by); }
    public void TeamKilled(int victim, int by) { Anger(Get(victim), 30f); AddGrudge(victim, by, 55f); Causes.Note(TemperCause.TeamKill, victim, by); }
    public void LetDown(int id, int by) { Anger(Get(id), 6f); AddGrudge(id, by, 16f); Causes.Note(TemperCause.NoTrade, id, by); } // no trade, bait
    public void DiedAlone(int id) { Anger(Get(id), 5f); Causes.Note(TemperCause.DiedAlone, id); }

    // Everybody on the team saw it. "by" = who is to blame, -1 = nobody in particular.
    public void TeamLetDown(TemperCause cause, int by, IEnumerable<int> team, float points)
    {
        foreach (int id in team)
        {
            if (id == by) continue;
            Anger(Get(id), points);
            Causes.Note(cause, id, by);
        }
    }

    public void Traded(int dead, int by) { AddBuddies(dead, by, 12f); Forgive(dead, by, 8f); }
    public void Gifted(int from, int to) { AddBuddies(from, to, 18f); Forgive(to, from, 20f); Calm(Get(to), 8f); }
    public void Helped(int id, int by) => AddBuddies(id, by, 10f);

    // Returns true if this multi-kill pulled an annoyed or tilted player out of it.
    public bool MultiKill(int id, int kills)
    {
        var p = Get(id);
        bool wasDown = MoodOf(id) is Mood.Annoyed or Mood.Tilted;
        Calm(p, kills >= 3 ? 40f : 22f);
        p.Hype = Clamp(p.Hype + (kills >= 3 ? 22f : 8f));
        return wasDown && MoodOf(id) is not (Mood.Annoyed or Mood.Tilted);
    }

    public void ClutchWon(int id) { var p = Get(id); Calm(p, 45f); p.Hype = Clamp(p.Hype + 45f); }

    public void RoundEnded(int id, bool won, int roundKills)
    {
        var p = Get(id);
        p.DryStreak = roundKills > 0 ? 0 : p.DryStreak + 1;
        if (won)
        {
            p.LossStreak = 0;
            Calm(p, (roundKills >= 2 ? 25f : 11f) * p.Relief);
            p.Hype = Clamp(p.Hype + 7f);
        }
        else
        {
            p.LossStreak++;
            Anger(p, 5f + 3f * Math.Min(5, p.LossStreak - 1));
            if (roundKills == 0) Anger(p, 3f);
            if (p.DryStreak >= 4) Anger(p, 6f);
            if (p.LossStreak >= 2) Causes.Note(TemperCause.LossStreak, id);
            p.Hype *= 0.6f;
        }
    }

    // Called once per new round.
    public void Decay()
    {
        Causes.NextRound();
        foreach (var p in _players.Values)
        {
            p.Anger = Math.Max(0f, p.Anger * (1f - 0.1f * p.Cool) - 2f * p.Cool);
            p.Hype = Math.Max(0f, p.Hype * 0.75f - 2f);
            p.KilledThisRound = false;
        }
        foreach (var r in _relations.Values)
        {
            r.Grudge = Math.Max(0f, r.Grudge * 0.85f - 2f);
            r.Buddies = Math.Max(0f, r.Buddies * 0.95f - 0.5f);
            r.Rival = Math.Max(0f, r.Rival * 0.95f - 0.5f);
        }
    }

    // Effect of a spoken line. "speaker" said it to or about "about".
    public void Spoken(string effect, int speaker, int about)
    {
        var a = Get(speaker);
        if (effect is "vent" or "moan") { Calm(a, 5f); return; }
        if (about < 0 || about == speaker) return;
        var b = Get(about);
        switch (effect)
        {
            case "flame": Anger(b, 9f); Causes.Note(TemperCause.Flamed, about, speaker); AddGrudge(about, speaker, 14f); Calm(a, 4f); break;
            case "nag": Anger(b, 4f); AddGrudge(about, speaker, 6f); break;
            case "answer": Calm(a, 3f); AddGrudge(about, speaker, 5f); break;
            case "praise": Calm(b, 7f); b.Hype = Clamp(b.Hype + 8f); AddBuddies(speaker, about, 9f); Forgive(about, speaker, 12f); break;
            case "support": Calm(b, 12f); AddBuddies(speaker, about, 8f); Forgive(about, speaker, 10f); break;
            case "sorry": Calm(b, 6f); Forgive(about, speaker, 25f); break;
            case "thanks": AddBuddies(speaker, about, 10f); break;
            case "makeup":
                Forgive(about, speaker, 60f); Forgive(speaker, about, 60f);
                Rel(speaker, about).HadGrudge = Rel(about, speaker).HadGrudge = false;
                AddBuddies(speaker, about, 20f);
                break;
            case "brag": Anger(b, 4f); AddRival(speaker, about, 18f); break;
            case "banter": AddRival(speaker, about, 14f); break;
        }
    }

    private Player Get(int id)
    {
        if (!_players.TryGetValue(id, out var p)) _players[id] = p = new Player();
        return p;
    }

    private Relation Rel(int from, int to)
    {
        if (!_relations.TryGetValue((from, to), out var r)) _relations[(from, to)] = r = new Relation();
        return r;
    }

    private static float Clamp(float v) => Math.Clamp(v, 0f, 100f);
    private static void Anger(Player p, float points) => p.Anger = Math.Clamp(p.Anger + points * p.Gain / p.Resilience, 0f, p.AngerCap);
    private static void Calm(Player p, float points) => p.Anger = Math.Max(0f, p.Anger - points);

    private void AddGrudge(int from, int to, float points)
    {
        if (from == to || to < 0) return;
        var r = Rel(from, to);
        // Pros keep it professional.
        r.Grudge = Clamp(r.Grudge + (Get(from).Tier == DialogueTier.Pro ? points * 0.2f : points));
        if (r.Grudge >= RelationAt) r.HadGrudge = true;
    }

    private void Forgive(int from, int to, float points)
    {
        if (_relations.TryGetValue((from, to), out var r)) r.Grudge = Math.Max(0f, r.Grudge - points);
    }

    private void AddBuddies(int a, int b, float points)
    {
        if (a == b || a < 0 || b < 0) return;
        Rel(a, b).Buddies = Clamp(Rel(a, b).Buddies + points);
        Rel(b, a).Buddies = Clamp(Rel(b, a).Buddies + points);
    }

    private void AddRival(int a, int b, float points)
    {
        if (a == b || a < 0 || b < 0) return;
        Rel(a, b).Rival = Clamp(Rel(a, b).Rival + points);
        Rel(b, a).Rival = Clamp(Rel(b, a).Rival + points);
    }
}
