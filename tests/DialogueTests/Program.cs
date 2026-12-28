using System.Reflection;
using HumanBots;
using HumanBots.Tests;

// dotnet run                      runs all tests (add --packs <dir> to test real packs too)
// dotnet run -- simulate ...      plays an offline match and prints the chat, see Simulator.Usage
return args.Length > 0 && args[0] == "simulate" ? Simulator.Run(args[1..]) : EngineTests.Run(Setup.Option(args, "--packs"));

namespace HumanBots.Tests
{
    internal static class Setup
    {
        public static string Resource(string name)
        {
            using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            return stream == null ? "" : new StreamReader(stream).ReadToEnd();
        }

        // Situations are raised in every file of the plugin, not only in Comms.
        public static string Wiring() => string.Concat(Assembly.GetExecutingAssembly().GetManifestResourceNames().Where(n => n.StartsWith("wiring") && n.EndsWith(".cs")).Select(Resource));

        public static DialogueSchema Schema() => DialogueSchema.Parse(Resource("HumanBots.schema.json"));
        public static string Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "fixtures", name);

        public static string? Option(string[] args, string name)
        {
            int i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        }
    }

    internal sealed class FakePlayer
    {
        public required int Id;
        public required string Name;
        public required bool IsCt;
        public bool IsBot = true, Alive = true, Present = true, Kit, Util;
        public int UserId, Kills, Deaths, Elo = 13500;
        public string Gun = "";
        public DialogueTier Tier = DialogueTier.Mid;
        public InfoLevel Level = InfoLevel.Basic;
        public Persona Tags = Persona.Team;
        public double Chattiness = 1.0;
    }

    // A pretend server: players, score and clock, no game.
    internal sealed class FakeHost : IDialogueHost
    {
        public readonly List<FakePlayer> Players = new();
        public readonly List<(float At, int Round, SaidLine Line)> Said = new();
        public MatchView View = new(0, 0, 5, 24, 0, 0, false, false, false, false);
        public float Now { get; set; } = 100f;

        public FakePlayer this[int id] => Players.First(p => p.Id == id);

        public IReadOnlyList<Speaker> Roster() => Players.Where(p => p.Present).Select(p => new Speaker
        {
            Id = p.Id, UserId = p.UserId, Name = p.Name, IsCt = p.IsCt, IsBot = p.IsBot, Tier = p.Tier, Level = p.Level, Tags = p.Tags,
            Chattiness = p.Chattiness, Kills = p.Kills, Deaths = p.Deaths
        }).ToList();

        public SpeakerState StateOf(Speaker s)
        {
            foreach (var p in Players)
                if (p.Id == s.Id) return !p.Present || p.UserId != s.UserId ? SpeakerState.Gone : p.Alive ? SpeakerState.Alive : SpeakerState.Dead;
            return SpeakerState.Gone;
        }

        public (bool Kit, bool Utility) GearOf(Speaker s) => (this[s.Id].Kit, this[s.Id].Util);
        public MatchView Match() => View;
        public void Say(in SaidLine line) => Said.Add((Now, View.Round, line));
    }
}
