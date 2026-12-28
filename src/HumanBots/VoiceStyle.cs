namespace HumanBots;

// How a line is said. Pure logic, no game access: situation and mood in, delivery out.

public enum VoiceTone { Calm, Firm, Urgent, Hyped, Annoyed, Quiet }

// Tempo changes speed only, Pitch only the height, Gain is loudness. Push 0..1 = how hard the voice is compressed, like somebody close to the mic.
// Melody = wanted range of the speech melody in semitones. Flat voices are widened towards it, lively ones stay as they are.
public readonly record struct Delivery(double Tempo, double Pitch, double Gain, double Push, double Melody);

public static class VoiceStyle
{
    public static Delivery Of(VoiceTone tone) => tone switch
    {
        VoiceTone.Firm => new(1.04, 1.00, 1.05, 0.45, 7),
        VoiceTone.Urgent => new(1.13, 1.035, 1.22, 0.75, 9),
        VoiceTone.Hyped => new(1.07, 1.045, 1.18, 0.60, 10),
        VoiceTone.Annoyed => new(1.02, 0.985, 1.08, 0.55, 8),
        VoiceTone.Quiet => new(0.98, 0.985, 0.72, 0.25, 4),
        _ => new(1.00, 1.00, 0.95, 0.35, 6.5)
    };

    // The situation decides, the mood of the player colours it. A fight always wins over the mood.
    public static VoiceTone ToneOf(string situation, DialogueClass cls, Mood mood, bool fighting, bool soloClutch)
    {
        if (soloClutch) return VoiceTone.Quiet;
        if (situation is "info.death" or "info.death_awp" or "clutch.backseat") return VoiceTone.Firm; // already dead, no more hurry
        if (cls == DialogueClass.Info) return fighting || situation is "info.first_contact" or "info.count" ? VoiceTone.Urgent : VoiceTone.Firm;
        if (situation is "mid.exec_now" or "mid.fake_pivot" or "mid.low_time" or "mid.abort_push" or "bomb.no_time" or "micro.blinded" or "micro.stick_defuse" or "plan.t.aggro_rush")
            return VoiceTone.Urgent;
        if (situation is "micro.ninja_defuse" or "micro.trigger_discipline" or "micro.wait_smoke" or "mid.lurk_role") return VoiceTone.Quiet;
        if (situation.StartsWith("praise.", StringComparison.Ordinal) || situation.StartsWith("round.won", StringComparison.Ordinal) || situation == "clutch.won")
            return mood is Mood.Tilted ? VoiceTone.Calm : VoiceTone.Hyped;
        if (situation.StartsWith("strat.", StringComparison.Ordinal) || situation.StartsWith("drama.", StringComparison.Ordinal)
            || situation is "tilt.loss_streak" or "tilt.bad_stats" or "tilt.whiff" or "round.throwing")
            return mood == Mood.Calm && situation == "tilt.whiff" ? VoiceTone.Calm : VoiceTone.Annoyed;
        if (fighting) return VoiceTone.Urgent;
        if (cls == DialogueClass.Social) return mood switch { Mood.Hyped => VoiceTone.Hyped, Mood.Annoyed or Mood.Tilted => VoiceTone.Annoyed, _ => VoiceTone.Calm };
        return cls == DialogueClass.Plan ? VoiceTone.Firm : VoiceTone.Calm;
    }

    // Only voice callouts a human would make on mic; banter, jokes, and score-flaming stay in text chat.
    private static readonly string[] SpokenPrefixes =
    [
        "plan.", "eco.hero_buy", "eco.drop_", "eco.awp_buy", "eco.saving", "mid.", "info.",
        "micro.stick_defuse", "micro.smoke_fade", "micro.wait_smoke", "micro.wide_swing",
        "micro.blinded", "micro.fake_defuse", "micro.fake_plant",
        "bomb.", "clutch.enter", "clutch.won", "clutch.lost", "praise.",
        "social.sorry", "social.greet", "social.support", "social.halftime",
        "round.won", "round.lost", "round.comeback_hope", "tilt.whiff",
        "strat.no_trade", "strat.solo_push", "drama."
    ];

    public static bool IsSpoken(string situation)
    {
        foreach (string p in SpokenPrefixes)
            if (situation.StartsWith(p, StringComparison.Ordinal)) return true;
        return false;
    }

    // The model takes its melody from the punctuation.
    public static string Punctuate(string spoken, VoiceTone tone)
    {
        if (spoken.Length < 2 || tone is not (VoiceTone.Urgent or VoiceTone.Hyped) || spoken[^1] != '.' || spoken.EndsWith("..", StringComparison.Ordinal)) return spoken;
        return spoken[..^1] + "!";
    }
}
