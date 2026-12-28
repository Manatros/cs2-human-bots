namespace HumanBots.Tests;

// The angry part of the simulated match: the same causes, acts and lines as HumanBots.Temper.cs.
internal sealed partial class Simulator
{
    private static readonly HashSet<string> TemperNames = Setup.Schema().Situations.Values.Where(s => s.Temper).Select(s => s.Name).Append("social.calm_down").ToHashSet();
    public static bool IsTemper(in SaidLine line) => TemperNames.Contains(line.Situation);

    private readonly TemperDirector _temper;
    private readonly Random _angerRng = new(5); // apart, so the rest of the match stays comparable
    public FakeHost Host => _host;
    public readonly List<(int Round, bool IsCt, int Id, TemperAct Act, TemperCause Cause, Mood Mood)> Acts = new();
    public readonly List<(int Round, bool IsCt)> Lost = new();

    private TemperBot BotOf(FakePlayer p) => new(p.Id, p.IsCt, p.Level, _engine.Social.MoodOf(p.Id), p.Tags, _engine.Social.Causes.Latest(p.Id), _streak[p.IsCt ? 1 : 0]);

    private void Acted(FakePlayer p, TemperAct act)
    {
        Acts.Add((_round, p.IsCt, p.Id, act, _engine.Social.Causes.Latest(p.Id), _engine.Social.MoodOf(p.Id)));
        Fact($"{p.Name} is {_engine.Social.MoodOf(p.Id)}: {TemperRules.NameOf(act)} because of {TemperRules.NameOf(_engine.Social.Causes.Latest(p.Id))}");
    }

    private FakePlayer? TemperBuy(List<FakePlayer> team)
    {
        foreach (var p in team.OrderBy(_ => _angerRng.Next()))
        {
            if (!p.IsBot || p.Gun.Length > 0 || !_temper.Try(BotOf(p), TemperAct.ForceBuy)) continue;
            Acted(p, TemperAct.ForceBuy);
            Comm(new DialogueRequest("tilt.own_buy", p.IsCt) { SpeakerId = p.Id, Delay = 1.5f }.With(Token.Weapon, "deag"));
            return p;
        }
        return null;
    }

    private bool TemperKeeps(FakePlayer donor, FakePlayer broke)
    {
        if (!_temper.Try(BotOf(donor), TemperAct.NoDrop)) return false;
        Acted(donor, TemperAct.NoDrop);
        Comm(new DialogueRequest("tilt.no_drop", donor.IsCt) { SpeakerId = donor.Id, AboutId = broke.Id, Delay = 1.5f });
        return true;
    }

    private void TemperPlan(bool ct)
    {
        foreach (var p in Side(ct).Where(p => p.IsBot).OrderBy(_ => _angerRng.Next()).ToList())
        {
            var act = ct ? _temper.Pick(BotOf(p), TemperAct.SoloPush, TemperAct.Bait, TemperAct.NoRotate, TemperAct.KnifeOut)
                : _temper.Pick(BotOf(p), TemperAct.SoloPush, TemperAct.Bait, TemperAct.KnifeOut);
            if (act is not { } chosen) continue;
            Acted(p, chosen);
            if (chosen == TemperAct.SoloPush) Comm(new DialogueRequest("tilt.own_way", ct) { SpeakerId = p.Id });
        }
    }

    private void DiedAlone(FakePlayer victim, string place)
    {
        if (_angerRng.NextDouble() >= 0.3) return;
        _engine.Social.DiedAlone(victim.Id);
        Comm(new DialogueRequest("tilt.died_alone", victim.IsCt) { SpeakerId = victim.Id, Who = Who.Dead }.With(Token.Place, place));
    }

    private void TemperLosers(int side, bool ct)
    {
        Lost.Add((_round, ct));
        var social = _engine.Social;
        var team = Side(ct).Select(p => p.Id).ToList();
        if (_clutch[side] >= 0)
        {
            social.TeamLetDown(TemperCause.LostClutch, _clutch[side], team, 3f);
            Comm(new DialogueRequest("strat.clutch_blame", ct) { AboutId = _clutch[side], Delay = 1.3f });
        }
        if (!ct && !_planted && _host.Now - _liveAt >= 60f)
        {
            social.TeamLetDown(TemperCause.NoPlant, -1, team, 3f);
            Comm(new DialogueRequest("strat.no_plant", false) { Delay = 1.3f });
        }
        if (_dissenter[side] >= 0 && _planCaller[side] >= 0) social.TeamLetDown(TemperCause.BadCall, _planCaller[side], [_dissenter[side]], 3f);
        foreach (var p in Side(ct))
            if (p.Alive && _deaths[side] >= 4 && RoundRules.Baited(_damageBy.ContainsKey(p.Id), _untraded.GetValueOrDefault(p.Id), p.Id == _clutch[side]))
                social.TeamLetDown(TemperCause.Baited, p.Id, team, 3f);
    }
}
