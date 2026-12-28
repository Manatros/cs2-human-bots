namespace HumanBots;

// How much information a player of a rank passes on and picks up. No game API in this file, so the rules can be tested offline.
// The numbers are estimates: no public source counts callouts per round and rank. See docs/INFORMATION.md.
public enum InfoLevel { Silent, Sparse, Basic, Good, Strong, Pro }

// CallInfo  = chance that a bot says a contact it saw or heard itself
// InfoCap   = information lines of one bot per round (the caller gets one more from Basic on)
// CallPlan  = chance that a team of this level has a called plan in a round. Without a call there is no common plan.
// Radar     = chance that a bot notices an enemy who is only on the radar because a teammate sees him
// Heed      = chance that a bot acts on a call of a teammate
// Delay     = seconds between a contact and the moment a teammate can use it
public readonly record struct CommsProfile(double CallInfo, int InfoCap, double CallPlan, double Radar, double Heed, float Delay);

public static class CommsRules
{
    public static InfoLevel LevelOf(int elo) => elo switch
    {
        < 5500 => InfoLevel.Silent,   // c_s2, p5k
        < 11000 => InfoLevel.Sparse,  // c_se, c_gn2, p10k
        < 16000 => InfoLevel.Basic,   // c_mg1, p15k
        < 22000 => InfoLevel.Good,    // c_dmg, p20k
        < 29000 => InfoLevel.Strong,  // c_lem, p25k, c_ge
        _ => InfoLevel.Pro
    };

    public static CommsProfile ProfileOf(InfoLevel level) => level switch
    {
        InfoLevel.Silent => new(0.06, 1, 0.10, 0.10, 0.25, 3.0f),
        InfoLevel.Sparse => new(0.20, 1, 0.30, 0.25, 0.45, 2.2f),
        InfoLevel.Basic => new(0.42, 2, 0.60, 0.50, 0.65, 1.5f),
        InfoLevel.Good => new(0.65, 3, 0.85, 0.75, 0.80, 1.0f),
        InfoLevel.Strong => new(0.82, 3, 0.95, 0.90, 0.90, 0.7f),
        _ => new(0.95, 4, 1.00, 0.97, 0.97, 0.4f)
    };

    // Goal for the whole team: spoken or typed information and plan lines per round and side, without banter.
    public static (double Min, double Max) TeamLinesPerRound(InfoLevel level) => level switch
    {
        InfoLevel.Silent => (0.0, 0.8),
        InfoLevel.Sparse => (0.5, 1.8),
        InfoLevel.Basic => (1.5, 3.2),
        InfoLevel.Good => (2.5, 4.5),
        InfoLevel.Strong => (3.0, 5.5),
        _ => (4.0, 7.0)
    };

    // Hard limits per team and round by the level of the living team. Total covers info, plans and micro calls.
    public static (int Info, int Plan, int Micro, int Social, int Total) TeamCaps(InfoLevel level) => level switch
    {
        InfoLevel.Silent => (1, 1, 1, 2, 2),
        InfoLevel.Sparse => (2, 2, 1, 3, 3),
        InfoLevel.Basic => (2, 2, 1, 4, 4),
        InfoLevel.Good => (3, 3, 1, 5, 5),
        InfoLevel.Strong => (4, 3, 1, 5, 6),
        _ => (5, 4, 1, 4, 7)
    };

    // Everything between information and banter: plan details, bomb, clutch and own plays. 1 = a pro.
    public static double Talk(InfoLevel level) => ProfileOf(level).CallInfo / ProfileOf(InfoLevel.Pro).CallInfo;

    // Banter shrinks as well, so a quiet team does not fill the silence with jokes.
    public static double Banter(InfoLevel level) => level switch
    {
        InfoLevel.Silent => 0.12,
        InfoLevel.Sparse => 0.4,
        InfoLevel.Basic => 0.65,
        InfoLevel.Good => 0.9,
        _ => 1.0
    };

    // Chance that the round has a called plan: half the caller, half the team that has to talk with him.
    public static double PlanChance(InfoLevel caller, IReadOnlyCollection<InfoLevel> team) =>
        team.Count == 0 ? 0 : 0.5 * ProfileOf(caller).CallPlan + 0.5 * team.Average(l => ProfileOf(l).CallPlan);
}
