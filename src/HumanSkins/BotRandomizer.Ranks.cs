using System.Globalization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using Microsoft.Extensions.Logging;

namespace BotRandomizer;

// Skins by rank. HumanBots names the rank of every bot with bot_skins_rank; without it the cvar counts.
public sealed partial class BotRandomizerPlugin
{
    public FakeConVar<string> SkinsMode = new("bot_skins_mode", "Skins of bots: rank = what a player of that rank would own, random = as in the original plugin", "rank");
    public FakeConVar<string> SkinsDefaultRank = new("bot_skins_default_rank", "Rank of bots without a rank from HumanBots: p5k to p25k, c_s2 to c_ge, pro or a Premier rating", "p15k");
    public FakeConVar<string> SkinsSeed = new("bot_skins_seed", "Another value gives every bot another inventory", "0");

    private readonly Dictionary<int, int> _botElo = [];
    private readonly Dictionary<int, (int UserId, string Name)> _botNames = [];
    private readonly Dictionary<string, int> _rerolls = [];
    private RankRoller? _ranks;
    private int? _globalElo;

    private bool ByRank => _ranks is not null && !SkinsMode.Value.Trim().Equals("random", StringComparison.OrdinalIgnoreCase);

    private void LoadRanks()
    {
        // The rank for all bots, already known before HumanBots has named the first one.
        AddCommandListener("humanbots_rank", (player, command) =>
        {
            if (player is null && command.ArgCount >= 2 && _ranks is not null)
            {
                _globalElo = _ranks.Ranks.TryGetElo(command.GetArg(1), out int elo) ? elo : null;
                _botElo.Clear();
            }
            return HookResult.Continue;
        });
        ReadRankTables();
    }

    private bool ReadRankTables()
    {
        if (_catalog is null || _roller is null) return false;
        try
        {
            var table = RankTable.Load(Path.Combine(ModuleDirectory, "skin_ranks.json"));
            var prices = PriceTable.Load(Path.Combine(ModuleDirectory, "skin_prices.json"), Path.Combine(ModuleDirectory, "skin_names.json"));
            var charms = CharmPlacementCatalog.Load(Path.Combine(ModuleDirectory, "charm_placements.json"), _catalog);
            _ranks = new RankRoller(_catalog, charms, table, prices, _roller.WearAllocator);
            _prices = prices;
            foreach (string item in _ranks.UnknownPopular()) Logger.LogWarning("[HumanSkins] skin_ranks.json, popular: no item named {Item}", item);
            Logger.LogInformation("[HumanSkins] {Bands} ranks loaded, mode {Mode}", table.Bands.Length, SkinsMode.Value);
            return true;
        }
        catch (Exception exception)
        {
            Logger.LogError(exception, "[HumanSkins] skin_ranks.json, skin_prices.json or skin_names.json is invalid; {Rest}", _ranks is null ? "skins stay random" : "the old tables stay");
            return false;
        }
    }

    private PriceTable? _prices;

    private BotCosmeticLoadout RollFor(CCSPlayerController player, byte team, int? music)
    {
        if (!ByRank) return _roller!.RollLoadout(team, music);
        var loadout = _ranks!.Roll(IdentityOf(player), EloOf(player.Slot), team);
        Server.PrintToConsole($"[HumanSkins] inventory slot={player.Slot} team={team} {Describe(loadout)}\n");
        return loadout;
    }

    private WeaponCosmeticSelection? WeaponFor(BotCosmeticLoadout loadout, ushort defIndex)
        => loadout.Profile is null ? _roller!.GetOrCreateWeapon(loadout, defIndex) : _ranks?.GetOrCreateWeapon(loadout, defIndex);

    private int EloOf(int slot)
    {
        if (_botElo.TryGetValue(slot, out int elo)) return elo;
        if (_globalElo is int global) return global;
        return _ranks!.Ranks.TryGetElo(SkinsDefaultRank.Value, out elo) ? elo : 15000;
    }

    // The first name counts: plugins that hide bots may rename them during a match.
    private string IdentityOf(CCSPlayerController player)
    {
        int userId = player.UserId ?? -1;
        if (!_botNames.TryGetValue(player.Slot, out var known) || known.UserId != userId)
            _botNames[player.Slot] = known = (userId, string.IsNullOrWhiteSpace(player.PlayerName) ? $"slot {player.Slot}" : player.PlayerName);
        return $"{SkinsSeed.Value}|{known.Name}|{_rerolls.GetValueOrDefault(known.Name)}";
    }

    private void CountReroll(CCSPlayerController player)
    {
        if (!ByRank) return;
        IdentityOf(player);
        string name = _botNames[player.Slot].Name;
        _rerolls[name] = _rerolls.GetValueOrDefault(name) + 1;
    }

    // True after a new rank, seed, mode or table. Without one of these a bot keeps his things.
    private bool IsOutdated(CCSPlayerController player)
    {
        if (!_states.TryGet(player.Slot, out var state)) return false;
        var profile = state.Loadout.Profile;
        if (!ByRank) return profile is not null;
        return profile is null || !ReferenceEquals(profile.Band, _ranks!.Ranks.BandOf(EloOf(player.Slot))) || profile.Identity != IdentityOf(player);
    }

    private void ForgetBot(int slot)
    {
        _botElo.Remove(slot);
        _botNames.Remove(slot);
    }

    private void ForgetBots()
    {
        _botElo.Clear();
        _botNames.Clear();
    }

    [ConsoleCommand("bot_skins_rank", "Rank of one bot, sent by HumanBots: reset | <slot> <rank or Premier rating>")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void OnSkinsRankCommand(CCSPlayerController? player, CommandInfo command)
    {
        if (command.ArgCount == 2 && command.GetArg(1) == "reset") { _botElo.Clear(); return; }
        if (_ranks is null) return;
        if (command.ArgCount < 3 || !int.TryParse(command.GetArg(1), out int slot) || slot is < 0 or > 63 || !_ranks.Ranks.TryGetElo(command.GetArg(2), out int elo))
        {
            command.ReplyToCommand("Usage: bot_skins_rank reset | <slot> <rank or Premier rating>");
            return;
        }
        _botElo[slot] = elo;
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot is not { IsValid: true, IsBot: true, IsHLTV: false } || !IsPlayableTeam(bot.TeamNum) || !IsOutdated(bot)) return;
        // Only after a change of rank, and HumanBots sends at the round start: knife, gloves and agent change in the freeze time.
        ConsumePendingReroll(bot);
        RestoreBot(slot, CosmeticScope.Agent | CosmeticScope.MusicKit | CosmeticScope.Knife | CosmeticScope.Gloves);
    }

    [ConsoleCommand("bot_skins_reload", "Read skin_ranks.json and skin_prices.json again; bots change at the next round start")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void OnSkinsReloadCommand(CCSPlayerController? player, CommandInfo command)
        => command.ReplyToCommand(ReadRankTables() ? "[HumanSkins] tables loaded, valid from the next round start" : "[HumanSkins] tables not loaded, see the log");

    [ConsoleCommand("bot_skins_show", "List what every bot owns, with rough prices")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void OnSkinsShowCommand(CCSPlayerController? player, CommandInfo command)
    {
        foreach (var bot in Utilities.GetPlayers().Where(p => p is { IsValid: true, IsBot: true, IsHLTV: false } && IsPlayableTeam(p.TeamNum)))
        {
            if (GetOrCreateState(bot) is not { } state) continue;
            command.ReplyToCommand($"[HumanSkins] {bot.Slot} {bot.PlayerName}: {Describe(state.Loadout)}");
        }
    }

    // For tests: what the engine really holds. A weapon taken from somebody else must show the paint of its first owner.
    [ConsoleCommand("bot_skins_check", "List the weapons bots carry with the paint, quality and StatTrak value stored in the item")]
    [CommandHelper(whoCanExecute: CommandUsage.SERVER_ONLY)]
    public void OnSkinsCheckCommand(CCSPlayerController? player, CommandInfo command)
    {
        foreach (var bot in Utilities.GetPlayers().Where(p => p is { IsValid: true, IsBot: true, IsHLTV: false } && p.PawnIsAlive))
        {
            if (!_states.TryGet(bot.Slot, out var state) || bot.PlayerPawn.Value is not { IsValid: true } pawn || pawn.WeaponServices is not { } services) continue;
            var parts = new List<string>();
            foreach (var weapon in services.MyWeapons.Select(h => h.Value))
            {
                if (weapon is not { IsValid: true } || weapon.AttributeManager?.Item is not { } item) continue;
                int paint = 0, kills = -1;
                foreach (var attribute in item.NetworkedDynamicAttributes.Attributes)
                {
                    if (attribute.AttributeDefinitionIndex == 6) paint = (int)attribute.Value;
                    if (attribute.AttributeDefinitionIndex == 80) kills = BitConverter.SingleToInt32Bits(attribute.Value);
                }
                bool knife = weapon.DesignerName is "weapon_knife" or "weapon_knife_t";
                bool known = knife || _catalog?.TryGetWeapon(item.ItemDefinitionIndex, out _) == true;
                if (!known) continue; // grenades, bomb, Zeus without a finish
                int own = knife ? state.Loadout.Knife?.PaintKit ?? 0 : WeaponFor(state.Loadout, item.ItemDefinitionIndex)?.PaintKit ?? 0;
                parts.Add($"{item.ItemDefinitionIndex}:{paint}:q{item.EntityQuality}{(kills >= 0 ? $":st{kills}" : "")}{(paint == own ? "" : $":other(own {own})")}");
            }
            var gloves = pawn.EconGloves;
            command.ReplyToCommand($"[HumanSkins] check slot={bot.Slot} gloves={(gloves.Initialized ? gloves.ItemDefinitionIndex : 0)}/{state.Loadout.Glove?.DefIndex ?? 0} {string.Join(" ", parts)}");
        }
    }

    private string Describe(BotCosmeticLoadout loadout)
    {
        if (loadout.Profile is not { } profile || _prices is null || _catalog is null) return "random";
        string Item(string name, int? statTrak, float wear, double usd)
            => string.Create(CultureInfo.InvariantCulture, $"{(statTrak is null ? "" : "StatTrak ")}{name} {wear:0.00} (${usd:0.##})");
        var weapons = _catalog.Weapons.Select(w => (w.DefIndex, Skin: _ranks!.GetOrCreateWeapon(loadout, w.DefIndex))).Where(w => w.Skin is not null).ToArray();
        double total = weapons.Sum(w => w.Skin!.Usd) + (loadout.Knife?.Usd ?? 0) + (loadout.Glove?.Usd ?? 0);
        string knife = loadout.Knife is { } k ? Item(_prices.NameOf(k.DefIndex, k.PaintKit), k.StatTrak, k.Wear, k.Usd) : "default";
        string gloves = loadout.Glove is { } g ? Item(_prices.NameOf(g.DefIndex, g.PaintKit), null, g.Wear, g.Usd) : "default";
        string best = string.Join(", ", weapons.OrderByDescending(w => w.Skin!.Usd).Take(3).Select(w => Item(_prices.NameOf(w.DefIndex, w.Skin!.PaintKit), w.Skin.StatTrak, w.Skin.Wear, w.Skin.Usd)));
        return string.Create(CultureInfo.InvariantCulture, $"rank={profile.Band.Id} total=${total:0} skins={weapons.Length}/{_catalog.WeaponCount} knife={knife} gloves={gloves} agent={(loadout.AgentModel is null ? "default" : loadout.AgentDefIndex.ToString())} best={best}");
    }
}
