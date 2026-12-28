using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

// Calls by rank: who saw or heard an enemy, whether the round has a called plan, and what a line that really went out
// means for the teammates. How much is said is decided in CommsRules.cs and Dialogue.cs.
public sealed partial class HumanBotsPlugin
{
    private const float SightGap = 6f;       // out of sight for this long = seeing him again is worth a new call
    private const float FreshSight = 2f;     // somebody who lost sight of the enemy this recently still knows where he was
    private const float PlaceCell = 192f;
    private const float HearsPlant = 1500f;

    private bool _commsFull;          // humanbots_comms full: every rank talks as much as in v1.6.0
    private double _commsScale = 1.0;

    private readonly Dictionary<(int Viewer, int Enemy), float> _sightAt = new();
    private readonly Dictionary<(int Listener, int Enemy), float> _heardAt = new();
    private readonly Dictionary<(int Side, int Enemy), int> _toldDamage = new(); // damage a teammate really talked about
    private readonly Dictionary<(int X, int Y, int Z), string> _placeCells = new(); // map knowledge: where living players stood
    private readonly int[,] _commLines = new int[2, 4]; // [side, class], since the last log line
    private readonly int[] _callsHeard = new int[2], _callReactions = new int[2];

    private void CallsBeginRound()
    {
        _dialogue!.RankComms = !_commsFull;
        _dialogue.CommsScale = _commsFull ? 1.0 : _commsScale;
        _sightAt.Clear();
        _heardAt.Clear();
        _toldDamage.Clear();
        Array.Clear(_callsHeard);
        Array.Clear(_callReactions);
    }

    // ==================================================================
    // Is there a plan at all?
    // ==================================================================

    // Once per side and round. An order of a human is always a call.
    private bool RollPlanCall(bool isCt, List<CCSPlayerController> bots)
    {
        int side = SideIndex(isCt);
        if (_commsFull || bots.Count == 0 || _orders[side] != null) return true;
        if (_queuedBuys[side] is { Buy: not BuyOverride.Auto } buy && StillOnSide(buy.UserId, isCt)) return true;
        var levels = bots.Where(b => _identities.ContainsKey(b.Slot)).Select(b => LevelOf(_identities[b.Slot])).ToList();
        if (levels.Count == 0) return true;
        var caller = _igl[side] >= 0 && _identities.TryGetValue(_igl[side], out var id) ? LevelOf(id) : levels.Max();
        return _rng.NextDouble() < CommsRules.PlanChance(caller, levels) * _commsScale;
    }

    private InfoLevel LevelOf(BotIdentity id) => CommsRules.LevelOf(RankOf(id).Elo);

    // ==================================================================
    // First hand: own eyes and ears
    // ==================================================================

    // From the 0.4 s monitor.
    private void CommSenses(List<Unit> units, float now)
    {
        foreach (var u in units)
            if (PlaceNameOf(u.Ctrl) is { Length: > 0 } name) _placeCells[CellOf(u.Pos)] = name;

        foreach (var u in units)
        {
            if (!u.Ctrl.IsBot || _cr.Dead.Contains(u.Slot)) continue;
            foreach (var e in units)
            {
                if (e.IsCt == u.IsCt || _cr.Dead.Contains(e.Slot) || !CommSees(u.Ctrl, e.Ctrl)) continue;
                bool fresh = now - _sightAt.GetValueOrDefault((u.Slot, e.Slot), -99f) > SightGap;
                _sightAt[(u.Slot, e.Slot)] = now;
                if (fresh) CommSpot(u.Ctrl, e.Ctrl);
            }
        }

        CommHearing(units, now);
    }

    // Own ears, for the spoken call only: nothing goes into the shared memory. The place is as rough as the ears of the rank.
    private void CommHearing(List<Unit> units, float now)
    {
        foreach (var e in units)
        {
            if (_cr.Dead.Contains(e.Slot) || !_lastNoise.TryGetValue(e.Slot, out var noise)) continue;
            float gunAge = now - noise.GunAt, stepAge = now - noise.StepAt;
            foreach (var u in units)
            {
                if (u.IsCt == e.IsCt || !u.Ctrl.IsBot || _cr.Dead.Contains(u.Slot) || !_round.TryGetValue(u.Slot, out var st)) continue;
                var key = (u.Slot, e.Slot);
                if (now - _heardAt.GetValueOrDefault(key, -99f) <= SightGap || now - _sightAt.GetValueOrDefault(key, -99f) <= SightGap) continue;
                var ear = HearingOf(st.Rank);
                var sound = HearingRules.HeardSound(ear, u.Pos, e.Pos, gunAge, noise.Silenced, stepAge, noise.SilentStep, noise.Loudness);
                if (sound == SoundCall.None) continue;
                _heardAt[key] = now;
                if (PlaceAt(HearingRules.Blur(e.Pos, ear.Error, _rng)) is not { Length: > 0 } place) continue;
                int source = e.Slot;
                Comm(new DialogueRequest(sound == SoundCall.Shots ? "info.heard_shots" : "info.heard_steps", u.IsCt)
                {
                    SpeakerId = u.Slot, ContactId = source, Who = Who.Alive, Unseen = true, StillTrue = _ => !_cr.Dead.Contains(source)
                }.With(Token.Place, place));
            }
        }
    }

    // A bot sees an enemy it did not have in view for a while. The engine decides once per contact whether it says so.
    private void CommSpot(CCSPlayerController bot, CCSPlayerController enemy)
    {
        bool isCt = bot.Team == CsTeam.CounterTerrorist;
        int side = isCt ? SideCt : SideT, slot = enemy.Slot;
        bool first = !_cr.Contact[side];
        string place = PlaceNameOf(enemy);
        bool said = Comm(new DialogueRequest(first ? "info.first_contact" : "info.contact", isCt)
        {
            SpeakerId = bot.Slot, ContactId = slot, Who = Who.Alive, StillTrue = _ => !_cr.Dead.Contains(slot),
            SamePlaceAgain = place.Length > 0 && _lastKillPlaces[side].Contains(place)
        }.With(Token.Place, place).With(Token.Weapon, !first && ActiveWeapon(enemy) == "awp" ? "awp" : null));
        if (said) _cr.Contact[side] = true;
    }

    // Seen now or a moment ago, with the own eyes.
    private bool CommSaw(CCSPlayerController viewer, CCSPlayerController enemy) =>
        CommSees(viewer, enemy) || Server.CurrentTime - _sightAt.GetValueOrDefault((viewer.Slot, enemy.Slot), -99f) <= FreshSight;

    // What this player can know: his own hits, or what a teammate said about them.
    private int CommKnownHp(int viewer, bool viewerCt, int enemy) =>
        100 - Math.Max(_cr.Hits.GetValueOrDefault((viewer, enemy)), _toldDamage.GetValueOrDefault((viewerCt ? SideCt : SideT, enemy)));

    // The CT who can tell where the bomb goes down: close enough to hear it, or he knows somebody there. -1 = nobody.
    private int CommPlantWitness(float now)
    {
        if (_bombPos is not { } bomb) return -1;
        foreach (var u in _cachedUnits)
        {
            if (!u.IsCt || !u.Ctrl.IsValid || !u.Ctrl.IsBot || _cr.Dead.Contains(u.Slot)) continue;
            if (Vector3.Distance(u.Pos, bomb) <= HearsPlant || _know.KnownTo(u.Slot, true, now).Any(k => Vector3.Distance(k.Belief.Pos, bomb) < 900f)) return u.Slot;
        }
        return -1;
    }

    // ---- place names for positions nobody stands at ----

    private static (int X, int Y, int Z) CellOf(Vector3 p) =>
        ((int)MathF.Floor(p.X / PlaceCell), (int)MathF.Floor(p.Y / PlaceCell), (int)MathF.Floor(p.Z / 128f));

    // Learned while players walk around, so it says nothing about where anybody is now. Falls back to the letter of the site.
    private string PlaceAt(Vector3 pos)
    {
        var c = CellOf(pos);
        if (_placeCells.TryGetValue(c, out var exact)) return exact;
        for (int z = 0; z <= 1; z++)
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    if (_placeCells.TryGetValue((c.X + x, c.Y + y, c.Z - z), out var near) || _placeCells.TryGetValue((c.X + x, c.Y + y, c.Z + z), out near)) return near;
        return SiteNear(pos, 1200f);
    }

    // ==================================================================
    // A line went out
    // ==================================================================

    // Teammates only learn from a line that was said and that names a place. "help" moves nobody.
    private void CommPassOn(in SaidLine line)
    {
        int side = line.Speaker.IsCt ? SideCt : SideT;
        _commLines[side, line.Situation == "raw" ? (int)DialogueClass.Micro : (int)line.Class]++;
        if (line.Turn != 0) return;

        if (line.ContactId >= 0 && line.Class == DialogueClass.Info)
        {
            int damage = Number(line, "hp") is { } hp ? 100 - hp : Number(line, "dmg") ?? 0;
            var key = (side, line.ContactId);
            if (damage > 0) _toldDamage[key] = Math.Max(_toldDamage.GetValueOrDefault(key), damage);
        }

        bool aboutOne = line.ContactId >= 0 && line.Class == DialogueClass.Info && line.Tokens.ContainsKey("place") && !_cr.Dead.Contains(line.ContactId);
        if (!aboutOne && line.Situation is not ("info.count" or "mid.rotate_call")) return;
        int heard = _know.CallRolls, heeded = _know.CallsHeeded;
        Dictionary<int, Belief>? selected = null;
        if (line.Situation == "info.count" && (!line.Tokens.TryGetValue("place", out var place)
            || !_countEvidence.Remove((line.Speaker.Id, place), out selected))) return;
        NoteCalled(line.Speaker.Id, aboutOne ? line.ContactId : -1, Server.CurrentTime, selected);
        _callsHeard[side] += _know.CallRolls - heard;
        _callReactions[side] += _know.CallsHeeded - heeded;
    }

    private static int? Number(in SaidLine line, string token) =>
        line.Tokens.TryGetValue(token, out var text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

    // One line per side. heard_calls = teammates who had to decide about a call, reactions = those who act on it.
    // Banter after the round end is counted for the next line.
    private void LogComms()
    {
        var roster = CommRoster();
        foreach (bool isCt in new[] { false, true })
        {
            int side = isCt ? SideCt : SideT;
            var levels = roster.Where(s => s.IsBot && s.IsCt == isCt).Select(s => (int)s.Level).ToList();
            if (levels.Count == 0) continue;
            int Of(DialogueClass cls) => _commLines[side, (int)cls];
            Log($"comms R{_roundNo} side={(isCt ? "CT" : "T")} level={(InfoLevel)(int)Math.Round(levels.Average())} plan_called={(PlanOf(isCt).Called ? 1 : 0)} "
                + $"info={Of(DialogueClass.Info)} plan={Of(DialogueClass.Plan)} other={Of(DialogueClass.Micro)} banter={Of(DialogueClass.Social)} "
                + $"heard_calls={_callsHeard[side]} reactions={_callReactions[side]}");
        }
        Array.Clear(_commLines);
    }

    // ==================================================================
    // Commands
    // ==================================================================

    [ConsoleCommand("humanbots_comms", "How much bots tell each other: humanbots_comms rank (by rank, default) | full (every rank as much as in v1.6.0)")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdComms(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (IsAuthorized(caller, cmd)) SetComms(cmd.ArgCount >= 2 ? cmd.GetArg(1) : null, Answerer(cmd));
    }

    private void SetComms(string? value, Action<string> reply)
    {
        if (value != null)
        {
            var arg = value.Trim().ToLowerInvariant();
            if (arg is not ("rank" or "full")) { reply("Usage: humanbots_comms rank|full"); return; }
            _commsFull = arg == "full";
        }
        reply($"[HumanBots] comms={(_commsFull ? "full" : "rank")} scale={_commsScale.ToString("0.0#", CultureInfo.InvariantCulture)} (applies from next round)");
    }

    [ConsoleCommand("humanbots_comms_scale", "Multiplies calls and called plans in rank mode, not banter: humanbots_comms_scale 0.0..2.0")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdCommsScale(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount >= 2)
        {
            if (!double.TryParse(cmd.GetArg(1).Trim(), NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out double scale) || scale > 2.0)
            {
                Answer(cmd, "Usage: humanbots_comms_scale 0.0..2.0");
                return;
            }
            _commsScale = scale;
        }
        SetComms(null, Answerer(cmd));
    }
}
