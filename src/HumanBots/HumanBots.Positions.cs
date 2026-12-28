using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Human position claiming (!play a|b|mid or natural team chat), bot position callouts at round start,
// and rank-dependent MOBA-style lane yielding when a human walks into a bot's zone without comms.
public sealed partial class HumanBotsPlugin
{
    private readonly Dictionary<int, PositionClaim> _humanClaims = new(); // userId -> explicit claim
    private readonly Dictionary<int, string> _humanLastCtZone = new();    // userId -> inferred habit from previous round
    private readonly Dictionary<int, (string Zone, float Since)> _humanCrowdWatch = new(); // userId -> crowding timer
    private readonly HashSet<int> _yieldedThisRound = new();
    private readonly HashSet<string> _yieldZoneDecided = new();           // prevents re-rolling another bot in the same zone
    private readonly bool[] _humanLedRound = new bool[2];
    private float _nextYieldCheckAt;

    private void ResetPositionsForRound()
    {
        _humanCrowdWatch.Clear();
        _yieldedThisRound.Clear();
        _yieldZoneDecided.Clear();
        _humanLedRound[0] = _humanLedRound[1] = false;
        _nextYieldCheckAt = 0f;
        // Clear non-sticky claims and drop sticky claims whose owner swapped sides at halftime.
        foreach (var (uid, claim) in _humanClaims.ToList())
        {
            if (!claim.Sticky || !StillOnSide(uid, claim.IsCt)) _humanClaims.Remove(uid);
        }
    }

    private void ForgetHumanClaims(int? userId)
    {
        if (userId is not { } uid) return;
        _humanClaims.Remove(uid);
        _humanLastCtZone.Remove(uid);
        _humanCrowdWatch.Remove(uid);
    }

    private void ClearAllHumanClaims()
    {
        _humanClaims.Clear();
        _humanLastCtZone.Clear();
        _humanCrowdWatch.Clear();
        _yieldedThisRound.Clear();
        _yieldZoneDecided.Clear();
    }

    // Collects human claimed or inferred CT zones so TakePosts reserves slots for them instead of double-stacking.
    private List<string> HumanCtZones()
    {
        var zones = new List<string>();
        foreach (var p in Utilities.GetPlayers())
        {
            if (!IsLivingHuman(p) || p.Team != CsTeam.CounterTerrorist || p.UserId is not { } uid) continue;
            if (_humanClaims.TryGetValue(uid, out var claim) && claim.IsCt) zones.Add(claim.Zone);
            else if (_humanLastCtZone.TryGetValue(uid, out var habit)) zones.Add(habit);
        }
        return zones;
    }

    // Explicit !play / !hold / !pos or natural team-chat claim ("i go b", "playing mid").
    private string ClaimHumanPosition(CCSPlayerController player, string rawZone, bool sticky)
    {
        string? zone = PositionRules.NormalizeZone(rawZone);
        if (zone == null) return "usage: !play a|b|mid [match]";
        if (player.UserId is not { } uid) return "could not register position";

        bool isCt = player.Team == CsTeam.CounterTerrorist;
        string pretty = PositionRules.PrettyZone(zone);
        // Debounce identical repeat claims within the same round so coach stats and bot acks don't inflate.
        if (_humanClaims.TryGetValue(uid, out var prev) && prev.Zone == zone && prev.IsCt == isCt && prev.Sticky == sticky)
            return $"position already set: {pretty}";

        _humanClaims[uid] = new PositionClaim(zone, sticky, isCt);
        if (isCt) _humanLastCtZone[uid] = zone;
        _humanLedRound[SideIndex(isCt)] = true;
        TrainerNoteHumanCall(player, isPositionClaim: true);
        // Rebalance live CT bots immediately if round is already live or in freeze with setup ready.
        if (isCt && _round.Count > 0 && !_bombPlanted && PlanOf(true).Setup is { } setup && _book != null)
        {
            if (_roundLiveAt <= 0f)
            {
                // Freeze time: TakePosts will pick up the claim at freeze end.
            }
            else if (Server.CurrentTime - _roundLiveAt < 25f)
            {
                RebalanceForHumanClaim(player, zone);
            }
            var ackBot = AliveBots(true).FirstOrDefault();
            if (ackBot != null)
                TeamChat(ackBot, Pick($"got it, you play {pretty}, we'll cover the rest", $"ok {pretty} is yours", $"copy, leaving {pretty} to you"), ChatPriority.High);
        }
        else if (!isCt && _round.Count > 0 && !_bombPlanted)
        {
            var ackBot = AliveBots(false).FirstOrDefault();
            if (ackBot != null)
                TeamChat(ackBot, Pick($"copy, you work {pretty}", $"ok you got {pretty}"), ChatPriority.High);
        }

        Log($"position claim [{(isCt ? "CT" : "T")}] zone={zone} sticky={(sticky ? 1 : 0)}");
        return sticky
            ? $"position locked: {pretty} for the match (!play clear to reset)"
            : $"position claimed: {pretty} for this round";
    }

    private void RebalanceForHumanClaim(CCSPlayerController human, string humanZone)
    {
        if (_book == null || PlanOf(true).Setup is not { } setup) return;
        var units = Snapshot();
        var desired = PositionRules.DesiredCounts(_book, setup, units.Count(u => u.IsCt));
        var occupants = BuildCtOccupants(units, overrideHumanSlot: human.Slot, overrideZone: humanZone);
        if (PositionRules.FindCrowdedYield(desired, occupants, ZoneCenter) is not { } move) return;
        ExecuteYieldMove(move, silentNotice: false);
    }

    // Bots call their assigned CT zones early in the round according to rank comms habits,
    // so a human player immediately knows who holds A, Mid, and B and can play around them.
    private void AnnounceCtPositions(List<Post> posts, HashSet<int> away)
    {
        if (!CommActive || _chatLevel <= 0 || posts.Count == 0) return;
        // Only announce when a human is on CT (or verbose chat), keeping pure bot-farm logs tidy.
        bool humanOnCt = Utilities.GetPlayers().Any(p => IsLivingHuman(p) && p.Team == CsTeam.CounterTerrorist);
        if (!humanOnCt && _chatLevel < 2) return;

        int gen = _roundGen;
        float delay = 0.9f;
        int announced = 0;
        foreach (var p in posts.OrderBy(_ => _rng.Next()))
        {
            if (away.Contains(p.Slot) || !_round.TryGetValue(p.Slot, out var st)) continue;
            if (_rng.NextDouble() >= PositionRules.PositionCallChance(st.Rank.Elo)) continue;
            if (++announced > 3) break; // keep comms concise and realistic

            int slot = p.Slot;
            string zone = PositionRules.PrettyZone(p.Spot.Zone);
            string kind = p.Spot.Kind;
            AddTimer(delay, () =>
            {
                if (gen != _roundGen || _bombPlanted) return;
                var bot = Utilities.GetPlayerFromSlot(slot);
                if (bot is not { IsValid: true, IsBot: true, PawnIsAlive: true }) return;
                string line = kind switch
                {
                    "awp" => Pick($"playing {zone} with awp", $"holding {zone} long", $"watching {zone}"),
                    "aggressive" => Pick($"pushing {zone} early", $"playing close {zone}", $"taking {zone} fast"),
                    _ => Pick($"playing {zone}", $"going {zone}", $"I got {zone}", $"holding {zone}")
                };
                TeamChat(bot, line, ChatPriority.Normal);
            }, TimerFlags.STOP_ON_MAPCHANGE);
            delay += Between(0.8, 1.5);
        }
    }

    private Vector3? ZoneCenter(string zone) => zone switch
    {
        "A" => SiteCenter("A"),
        "B" => SiteCenter("B"),
        "M" when SiteCenter("A") is { } a && SiteCenter("B") is { } b => (a + b) * 0.5f,
        _ => null
    };

    private string InferZoneAt(Vector3 pos)
    {
        string site = SiteNear(pos, 1150f);
        if (site.Length > 0) return site;
        if (ZoneCenter("M") is { } mid && Vector3.Distance(pos, mid) < 950f) return "M";
        if (_book != null)
        {
            var nearest = _book.Spots.Values.MinBy(s => Vector3.Distance(s.Pos, pos));
            if (nearest != null && Vector3.Distance(nearest.Pos, pos) < 650f) return nearest.Zone;
        }
        return "-";
    }

    private List<ZoneOccupant> BuildCtOccupants(List<Unit> units, int overrideHumanSlot = -1, string? overrideZone = null)
    {
        var list = new List<ZoneOccupant>();
        foreach (var u in units)
        {
            if (!u.IsCt) continue;
            bool isHuman = !u.Ctrl.IsBot;
            string zone;
            bool canMove = false;
            bool isAnchor = false;
            if (isHuman)
            {
                zone = u.Slot == overrideHumanSlot && overrideZone != null ? overrideZone : InferZoneAt(u.Pos);
            }
            else if (_nav.TryGetValue(u.Slot, out var nav) && PostOf(nav)?.Spot is { } spot)
            {
                zone = spot.Zone;
                isAnchor = spot.Kind == "anchor";
                canMove = nav.Mode == NavMode.Post && _round.TryGetValue(u.Slot, out var st)
                    && !st.Stubborn && !_plans[1].Rotated.Contains(u.Slot) && !_yieldedThisRound.Contains(u.Slot);
            }
            else
            {
                zone = InferZoneAt(u.Pos);
            }
            list.Add(new ZoneOccupant(u.Slot, zone, isHuman, canMove, isAnchor, u.Pos));
        }
        return list;
    }

    // MOBA-style lane yielding: if a human CT walks into a zone without calling it and causes an overstack,
    // a flexible bot notices after a rank-dependent delay and rotates to the open/under-covered site.
    private void CheckMobaYield(List<Unit> units, float now)
    {
        if (_book == null || _bombPlanted || _roundLiveAt <= 0f) return;
        float elapsed = now - _roundLiveAt;
        if (elapsed < 4f || elapsed > 30f || now < _nextYieldCheckAt) return;
        _nextYieldCheckAt = now + 0.8f;

        if (PlanOf(true).Setup is not { } setup || setup.Site.Length > 0) return; // stacks intentionally stack

        var humans = units.Where(u => u.IsCt && !u.Ctrl.IsBot && u.Ctrl.UserId != null).ToList();
        if (humans.Count == 0) return;

        // Remember each human's early-round CT zone for next-round habit awareness.
        foreach (var h in humans)
        {
            string z = InferZoneAt(h.Pos);
            if (z is "A" or "B" or "M" && h.Ctrl.UserId is { } uid)
            {
                if (elapsed > 10f && !_humanClaims.ContainsKey(uid)) _humanLastCtZone[uid] = z;
                if (!_humanCrowdWatch.TryGetValue(uid, out var w) || w.Zone != z)
                    _humanCrowdWatch[uid] = (z, now);
            }
        }

        var desired = PositionRules.DesiredCounts(_book, setup, units.Count(u => u.IsCt));
        var occupants = BuildCtOccupants(units);
        if (PositionRules.FindCrowdedYield(desired, occupants, ZoneCenter) is not { } move) return;
        if (_yieldZoneDecided.Contains(move.FromZone) || !_round.TryGetValue(move.BotSlot, out var botState)) return;

        // Check if the human in the crowded zone has stayed there long enough for this rank to notice.
        int elo = botState.Rank.Elo;
        float neededDelay = PositionRules.YieldDelaySeconds(elo);
        var crowdingHuman = humans.FirstOrDefault(h => h.Ctrl.UserId is { } uid
            && _humanCrowdWatch.TryGetValue(uid, out var w) && w.Zone == move.FromZone && now - w.Since >= neededDelay);
        if (crowdingHuman.Ctrl == null) return;

        // Decide once per crowded zone so low-rank bots don't re-roll across multiple teammates until one yields.
        _yieldZoneDecided.Add(move.FromZone);
        _yieldedThisRound.Add(move.BotSlot);
        if (_rng.NextDouble() >= PositionRules.YieldChance(elo))
        {
            // Low-rank bot failed to notice the double-stack; inform only the human crowding that zone.
            if (crowdingHuman.Ctrl.UserId is { } hUid)
                TrainerNoteDoubleStack(hUid, move.FromZone, move.ToZone);
            return;
        }

        ExecuteYieldMove(move, silentNotice: true);
    }

    private void ExecuteYieldMove(YieldMove move, bool silentNotice)
    {
        if (!PostAt(move.BotSlot, move.ToZone, 0f)) return;
        _yieldedThisRound.Add(move.BotSlot);
        var bot = Utilities.GetPlayerFromSlot(move.BotSlot);
        if (bot is { IsValid: true, IsBot: true, PawnIsAlive: true })
        {
            string from = PositionRules.PrettyZone(move.FromZone);
            string to = PositionRules.PrettyZone(move.ToZone);
            string line = silentNotice
                ? Pick($"looks like you got {from}, I'll rotate {to}", $"you're on {from}, I'm going {to}", $"leaving {from} to you, taking {to}")
                : Pick($"ok taking {to} instead", $"switching to {to}");
            TeamChat(bot, line, ChatPriority.High);
        }
        Log($"moba_yield slot={move.BotSlot} from={move.FromZone} to={move.ToZone} silent={(silentNotice ? 1 : 0)}");
    }

    // Supports !flash / !smoke quick human support requests: asks nearest bot with utility to throw toward the site/angle.
    private string RequestTeamUtility(CCSPlayerController caller, string nadeType)
    {
        bool isCt = caller.Team == CsTeam.CounterTerrorist;
        if (OrderBlocked(isCt) is { } blocked) return blocked;
        if (!CanThrow || _book == null || PositionOf(caller) is not { } pos)
            return $"no {nadeType} lineups available on this map";

        float now = Server.CurrentTime;
        string zone = InferZoneAt(pos);
        var team = AliveBots(isCt)
            .Where(b => _round.ContainsKey(b.Slot) && PositionOf(b) != null)
            .Select(b => new Thrower(b.Slot, PositionOf(b)!.Value, PositionOf(b)!.Value, NadesFor(b.Slot, _round[b.Slot]), zone == "-" ? "" : zone))
            .ToList();
        if (team.Count == 0) return "no bot teammates available";

        var targets = (isCt ? _book.CtNades : _book.T.SelectMany(t => t.Nades))
            .Where(n => n.Type == nadeType)
            .OrderBy(n => Vector3.Distance(n.Target, pos))
            .Take(6)
            .ToList();
        var jobs = PlanThrows(targets, team, 8f, 1100f);
        if (jobs.Count == 0) return $"no bot is in range for a {nadeType} here";

        var job = jobs[0];
        OrderThrow(job, now + 0.5f, "human_req", null);
        _humanLedRound[SideIndex(isCt)] = true;
        TrainerNoteHumanCall(caller, isPositionClaim: false);
        var bot = Utilities.GetPlayerFromSlot(job.Slot);
        if (bot is { IsValid: true })
            TeamChat(bot, Pick($"throwing {nadeType} now", $"{nadeType} coming", $"got you, throwing {nadeType}"), ChatPriority.High);
        return $"{bot?.PlayerName ?? "bot"} is throwing a {nadeType}";
    }
}
