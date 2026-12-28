using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Game wiring of rank-based anger and selfish acts. Rules and limits live in TemperRules.cs and DialogueSocial.cs.
public sealed partial class HumanBotsPlugin
{
    private const float DiedAloneRange = 1000f; // > 19 m from the nearest living teammate

    private readonly TemperDirector _temper = new(new Random());
    private double _temperScale = 1.0; // humanbots_temper 0.0..2.0, 0 = off
    private readonly int[] _temperLines = new int[2];
    private readonly int[] _temperActs = new int[2];

    private void TemperResetMatch()
    {
        _temper.Reset();
        Array.Clear(_temperLines);
        Array.Clear(_temperActs);
    }

    private void TemperForget(int slot) => _temper.Forget(slot);

    private void TemperBeginRound()
    {
        _dialogue!.RankTemper = true;
        _dialogue.TemperScale = _temperScale;
        _temper.Scale = _temperScale;
        _temper.BeginRound();
        Array.Clear(_temperActs);
        // _temperLines is cleared in LogTemper() (and TemperResetMatch()) so post-round blame lines are kept for the next log line, matching LogComms().
    }

    private bool HasTemperAct(int slot, TemperAct act) => _temper.Is(slot, act);

    private bool TemperBotOf(CCSPlayerController bot, bool isCt, out TemperBot result)
    {
        result = default;
        if (_dialogue == null || !bot.IsValid || !bot.IsBot || !_identities.TryGetValue(bot.Slot, out var id)) return false;
        result = new TemperBot(bot.Slot, isCt, LevelOf(id), _dialogue.Social.MoodOf(bot.Slot),
            CommTagsOf(id.Personality), _dialogue.Social.Causes.Latest(bot.Slot), _streaks[SideIndex(isCt)]);
        return true;
    }

    private void LogTemperAct(CCSPlayerController bot, in TemperBot tbot, TemperAct act)
    {
        _temperActs[SideIndex(tbot.IsCt)]++;
        Log($"temper R{_roundNo} side={(tbot.IsCt ? "CT" : "T")} bot={bot.PlayerName} level={tbot.Level} mood={tbot.Mood} act={TemperRules.NameOf(act)} cause={TemperRules.NameOf(tbot.Cause)}");
    }

    // A human order, a better mood, or being last alive ends an active selfish act.
    private void TemperStop(int slot, string reason)
    {
        if (_temper.ActOf(slot) is not { } act) return;
        _temper.Stop(slot);
        if (!_round.TryGetValue(slot, out var st)) return;
        st.TemperAgg = st.TemperTw = 0f;
        st.TemperSmokePush = 0.0;
        if (act == TemperAct.NoRotate && !st.IsLurkSplit) st.Stubborn = false;
        RefreshProfile(st, reason);
    }

    // ---- freeze time: force buy, refused drops, and selfish round acts ----

    // On a team eco, a tilted bot may refuse to save and buy anyway. Human !eco/!save orders are still obeyed.
    private bool TemperTryForceBuy(CCSPlayerController bot, bool isCt, TeamBuy buy, Loadout have)
    {
        if (!buy.ShouldEco || buy.IsPistol || buy.Override != BuyOverride.Auto) return false;
        if (have.Primary != null || buy.HeroSlot == bot.Slot || buy.GotDrop.Contains(bot.Slot) || Money(bot) < 700) return false;
        if (!TemperBotOf(bot, isCt, out var tbot) || !_temper.Try(tbot, TemperAct.ForceBuy)) return false;
        LogTemperAct(bot, in tbot, TemperAct.ForceBuy);
        return true;
    }

    private void TemperAnnounceForceBuy(CCSPlayerController bot, bool isCt, string? buyPlan)
    {
        if (string.IsNullOrWhiteSpace(buyPlan))
        {
            _temper.Stop(bot.Slot);
            return;
        }
        string? weapon = buyPlan.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(w => w is not ("vest" or "vesthelm" or "defuser"));
        if (weapon == null)
        {
            _temper.Stop(bot.Slot);
            return;
        }
        Comm(new DialogueRequest("tilt.own_buy", isCt)
        {
            SpeakerId = bot.Slot, Who = Who.Alive, Delay = 1.5f
        }.With(Token.Weapon, WeaponNames.Short(weapon)));
    }

    // Bot-to-bot virtual drops only. Human !drop requests are handled in DropForHuman and always obeyed.
    private bool TemperRefusesDrop(CCSPlayerController donor, CCSPlayerController broke, bool isCt)
    {
        if (!broke.IsBot || !TemperBotOf(donor, isCt, out var tbot)) return false;
        if (!_temper.Try(tbot, TemperAct.NoDrop)) return false;
        LogTemperAct(donor, in tbot, TemperAct.NoDrop);
        Comm(new DialogueRequest("tilt.no_drop", isCt) { SpeakerId = donor.Slot, AboutId = broke.Slot, Delay = 1.5f });
        return true;
    }

    // Freeze time: tilted bots may go off on their own, bait teammates, refuse to rotate, or run carelessly with the knife.
    // Skipped when a human player gave an active order for this side.
    private void TemperPlan(bool isCt, List<CCSPlayerController> team)
    {
        if (_dialogue == null || !CommActive || _orders[SideIndex(isCt)]?.UserId != null) return;
        foreach (var bot in team.OrderBy(_ => _rng.Next()).ToList())
        {
            if (!_round.TryGetValue(bot.Slot, out var st) || !TemperBotOf(bot, isCt, out var tbot)) continue;
            bool carrier = !isCt && CarriesBomb(bot);
            TemperAct? act = isCt
                ? _temper.Pick(tbot, TemperAct.SoloPush, TemperAct.Bait, TemperAct.NoRotate, TemperAct.KnifeOut)
                : carrier
                    ? _temper.Pick(tbot, TemperAct.SoloPush, TemperAct.KnifeOut)
                    : _temper.Pick(tbot, TemperAct.SoloPush, TemperAct.Bait, TemperAct.KnifeOut);
            if (act is not { } chosen) continue;
            LogTemperAct(bot, in tbot, chosen);
            ApplyTemperAct(bot, st, chosen);
        }
    }

    private void ApplyTemperAct(CCSPlayerController bot, BotRoundState st, TemperAct act)
    {
        switch (act)
        {
            case TemperAct.SoloPush:
                st.TemperAgg = +22f;
                st.TemperTw = -25f;
                st.TemperSmokePush = +0.18;
                RefreshProfile(st, "temper solo push");
                Comm(new DialogueRequest("tilt.own_way", st.IsCt) { SpeakerId = bot.Slot, Who = Who.Alive });
                break;
            case TemperAct.Bait:
                st.TemperAgg = -22f;
                st.TemperTw = -25f;
                RefreshProfile(st, "temper bait");
                break;
            case TemperAct.NoRotate:
                st.Stubborn = true;
                st.TemperTw = -20f;
                RefreshProfile(st, "temper no rotate");
                break;
            case TemperAct.KnifeOut:
                // Applied in StartKnifeSprints when freeze time ends.
                break;
        }
    }

    // A tilted T runs at the other site alone. With the bomb he at least goes where the team goes.
    private bool GoSoloIfTilted(SidePlan plan, CCSPlayerController bot)
    {
        if (plan.Site.Length == 0 || !HasTemperAct(bot.Slot, TemperAct.SoloPush)) return false;
        SetGoal(bot.Slot, CarriesBomb(bot) ? plan.Site : OtherSite(plan.Site), NavMode.Go, Between(220, 480), 1);
        return true;
    }

    // ---- live round: died alone and early save ----

    private void TemperDiedAlone(CCSPlayerController victim, float nearestMateDist, BotRoundState? st)
    {
        if (_dialogue == null || !victim.IsBot || nearestMateDist <= DiedAloneRange || st is { IsLurkSplit: true }) return;
        if (_rng.NextDouble() >= 0.45) return;
        _dialogue.Social.DiedAlone(victim.Slot);
        Comm(new DialogueRequest("tilt.died_alone", victim.Team == CsTeam.CounterTerrorist)
        {
            SpeakerId = victim.Slot, Who = Who.Dead
        }.With(Token.Place, PlaceNameOf(victim)));
    }

    // Tilted bots give up on the round and save a rifle earlier than normal (1 man down post-plant, or T down 2+ late).
    private void ConsiderTemperEarlySave(BotRoundState st, Unit u, float enemy, int tAlive, int ctAlive, float now)
    {
        if (st.SaveRolled || st.Hold != HoldKind.None || enemy < SaveEnemyDist) return;
        if (!st.IsCt && CarriesBomb(u.Ctrl)) return;
        bool ctEarly = _bombPlanted && st.IsCt && tAlive > ctAlive
            && _bombPos is { } bomb && Vector3.Distance(u.Pos, bomb) > SaveMinBombDist;
        bool tEarly = !_bombPlanted && !st.IsCt && ctAlive - tAlive >= 2 && RoundTimeLeft(now) < 55f;
        if (!ctEarly && !tEarly) return;
        if (ReadLoadout(u.Ctrl).Primary is not { } gun || !Rifles.Contains(gun)) return;
        if (!TemperBotOf(u.Ctrl, st.IsCt, out var tbot) || !_temper.Try(tbot, TemperAct.EarlySave)) return;

        if (!StartHold(st, HoldKind.Save, 60f, SaveEnemyDist, walk: false))
        {
            _temper.Stop(u.Slot);
            return;
        }
        st.SaveRolled = true;
        LogTemperAct(u.Ctrl, in tbot, TemperAct.EarlySave);
        CommsSave(u.Ctrl, gun);
    }

    // ---- round end: real causes for blame on the losing side ----

    private void TemperLosers(int side, bool isCt, IReadOnlyList<Speaker> roster)
    {
        if (_dialogue == null) return;
        var social = _dialogue.Social;
        var team = roster.Where(s => s.IsCt == isCt).Select(s => s.Id).ToList();
        int clutcher = _cr.ClutchSlot[side];
        if (clutcher >= 0 && CommPlayer(clutcher) != null)
        {
            social.TeamLetDown(TemperCause.LostClutch, clutcher, team, 3f);
            Comm(new DialogueRequest("strat.clutch_blame", isCt) { AboutId = clutcher, Delay = 1.3f });
        }
        if (!isCt && !_cr.Planted && _cr.LiveAt > 0f && Server.CurrentTime - _cr.LiveAt >= 60f)
        {
            social.TeamLetDown(TemperCause.NoPlant, -1, team, 3f);
            Comm(new DialogueRequest("strat.no_plant", false) { Delay = 1.3f });
        }
        if (_cr.Dissenter[side] >= 0 && _cr.PlanCaller[side] >= 0)
            social.TeamLetDown(TemperCause.BadCall, _cr.PlanCaller[side], [_cr.Dissenter[side]], 3f);
    }

    private IEnumerable<int> CommTeamSlots(bool isCt, bool deadOnly = false)
    {
        foreach (var p in Utilities.GetPlayers())
        {
            if (!CommPlaying(p) || (p.Team == CsTeam.CounterTerrorist) != isCt) continue;
            if (deadOnly && !_cr.Dead.Contains(p.Slot)) continue;
            yield return p.Slot;
        }
    }

    private void NoteTemperLine(in SaidLine line)
    {
        if (line.AllChat) return;
        if (TemperRules.CausesOf(line.Situation) != TemperCause.None || line.Situation is "strat.defend_self" or "social.calm_down")
            _temperLines[SideIndex(line.Speaker.IsCt)]++;
    }

    private void LogTemper()
    {
        var roster = CommRoster();
        foreach (bool isCt in new[] { false, true })
        {
            int side = SideIndex(isCt);
            var levels = roster.Where(s => s.IsBot && s.IsCt == isCt).Select(s => (int)s.Level).ToList();
            if (levels.Count == 0) continue;
            Log($"temper_round R{_roundNo} side={(isCt ? "CT" : "T")} level={(InfoLevel)(int)Math.Round(levels.Average())} "
                + $"lines={_temperLines[side]} acts={_temperActs[side]}");
        }
        Array.Clear(_temperLines);
    }

    // ---- command ----

    [ConsoleCommand("humanbots_temper", "Scales rank-based tilt and selfish acts in rank mode: humanbots_temper 0.0..2.0 (0 = off)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdTemper(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) SetTemper(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void SetTemper(string? value, Action<string> reply)
    {
        if (value != null)
        {
            if (!double.TryParse(value.Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double scale)
                || !double.IsFinite(scale) || scale < 0.0 || scale > TemperRules.MaxScale)
            {
                reply($"Usage: humanbots_temper 0.0..{TemperRules.MaxScale.ToString("0.0", CultureInfo.InvariantCulture)}");
                return;
            }
            _temperScale = scale;
        }
        reply($"[HumanBots] temper={_temperScale.ToString("0.0#", CultureInfo.InvariantCulture)} (0 = off, applies from next round)");
    }
}
