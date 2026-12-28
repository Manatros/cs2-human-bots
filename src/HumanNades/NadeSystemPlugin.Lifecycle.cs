using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Cvars;
using CounterStrikeSharp.API.Modules.Events;
using CounterStrikeSharp.API.Modules.Memory.DynamicFunctions;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.UserMessages;
using CounterStrikeSharp.API.Modules.Utils;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace NadeSystem;

public partial class NadeSystemPlugin : BasePlugin
{
    // ═══════════════════════════════════════════════════════════
    //  Load
    // ═══════════════════════════════════════════════════════════

    // * Initializes data, event handlers, listeners, and commands
    public override void Load(bool hotReload)
    {
        BotCost.WarmUp.Start(typeof(NadeSystemPlugin).Assembly);
        Directory.CreateDirectory(DataDir);
        LoadDb();

        On<EventRoundStart>(OnRoundStart);
        On<EventRoundFreezeEnd>(OnFreezeEnd);
        On<EventRoundEnd>(OnRoundEnd);
        On<EventPlayerDeath>(OnPlayerDeath);
        On<EventPlayerDisconnect>(OnPlayerDisconnect);
        RegisterListener<Listeners.OnTick>(() => Measured(nameof(OnTick), OnTick));
        // Track bomb planting state so bots can never throw grenades while planting (strict human-rule parity).
        On<EventBombBeginplant>((e, _) => { if (e.Userid is { IsValid: true } p) _plantingBots.Add((uint)p.Index); return HookResult.Continue; });
        On<EventBombAbortplant>((e, _) => { if (e.Userid is { IsValid: true } p) _plantingBots.Remove((uint)p.Index); return HookResult.Continue; });
        On<EventBombPlanted>((e, _) => { _plantingBots.Clear(); return HookResult.Continue; });
        On<EventGrenadeThrown>((e, _) => { if (e.Userid is { IsValid: true } p) _nativeThrown.Add((uint)p.Index); return HookResult.Continue; });
        On<EventWeaponFire>(OnWeaponFire);
        On<EventPlayerSound>(OnPlayerSound);
        RegisterListener<Listeners.OnMapStart>(_ =>
        {
            _throwGen++;
            _db.Clear();
            LoadDb();
            _cooldowns.Clear();
            _roundCountByTeam.Clear();
            _roundCountByBot.Clear();
            _replayBots.Clear();
            _nativeThrown.Clear();
            _plantingBots.Clear();
            _smokeCooldownBots.Clear();
            _roundSpendPerBot.Clear();
            _roundNadeMoneyPerBot.Clear();
            _earlySmokeCountByTeam.Clear();
            _botInFlashZone.Clear();
            _botFlashRatioWindow.Clear();
            _botLastFireTime.Clear();
            _poorBots.Clear();
            _probFailCooldown.Clear();
            ResetBeliefs();
            _ears.Clear();
            Array.Fill(_preparationShare, 1f);
        });
        
        AddCommand("bot_nades", "Control bots' nade throw mode (off/less/normal/more/max)", CmdBotNades);
        AddCommand("bot_nades_plan", "Planned smoke/flash target of a team: <t|ct> x y z radius seconds weight%", CmdNadesPlan);
        AddCommand("bot_nades_hear", "Hearing of one bot by rank: reset | <slot> <step range> <gunfire range> <position error>", CmdNadesHear);
        AddCommand("bot_nades_tell", "One bot may use what others saw: <slot> <speaker slot, -1 = radar> <enemy slot> <delay ms>", CmdNadesTell);
        AddCommand("bot_nades_throw", "One bot throws one lineup now: <slot> <lineup id> [reason]", CmdNadesThrow);
        AddCommand("bot_nades_prep", "Share of the random preparation throws of a team: <t|ct> <percent>", CmdNadesPrep);
        
        Server.PrintToConsole($"[NadeSystem] Loaded — {_db.Count} grenades in DB.");
    }

    public override void OnAllPluginsLoaded(bool hotReload) => ResolveApi();

    // The bots carry real grenades. Only this plugin throws them, otherwise the game's own bot code wastes them at random.
    private static void LetGameThrow(bool on) => Server.ExecuteCommand($"bot_allow_grenades {(on ? 1 : 0)}");

    public override void Unload(bool hotReload) => LetGameThrow(true);

    private void ResolveApi()
    {
        try { _api = BotCtrlCap.Get(); }
        catch { _api = null; }
    }


    // * Resets all per-round plugin state when a round starts
    private HookResult OnRoundStart(EventRoundStart @event, GameEventInfo info)
    {
        if (BotCost.WarmUp.TakeResult() is { } warm) Server.PrintToConsole($"[HumanNades] {warm}\n");
        ResolveApi();
        _throwGen++;
        LetGameThrow(true); // needed to buy them
        _roundOver  = false;
        _freezeEndTime = 0f;
        _roundCountByTeam.Clear();
        _roundCountByBot.Clear();
        _cooldowns.Clear();
        _replayBots.Clear();
        _plantingBots.Clear();
        _smokeCooldownBots.Clear();
        _roundSpendPerBot.Clear();
        _roundNadeMoneyPerBot.Clear();
        _earlySmokeCountByTeam.Clear();
        _botInFlashZone.Clear();
        _botFlashRatioWindow.Clear();
        // Information System
        ResetBeliefs();
        _botLastFireTime.Clear();
        foreach (var key in _probFailCooldown.Where(kv => kv.Value <= Server.CurrentTime).Select(kv => kv.Key).ToList())
            _probFailCooldown.Remove(key);
        // Save money for poor bots
        _poorBots.Clear();
        if (!IsPistolRound())
        {
            foreach (var bot in Utilities.FindAllEntitiesByDesignerName<CCSPlayerController>("cs_player_controller"))
            {
                if (!bot.IsValid || !bot.IsBot) continue;
                // Mark bots with < 2800 as poor
                if (bot.InGameMoneyServices?.Account < 2800)
                    _poorBots.Add((uint)bot.Index);
            }
        }
        return HookResult.Continue;
    }

    // * Records the time when the freeze period ends
    private HookResult OnFreezeEnd(EventRoundFreezeEnd @event, GameEventInfo info)
    {
        _freezeEndTime = Server.CurrentTime;
        // Players still buy for some seconds after the freeze time.
        int gen = _throwGen;
        AddTimer(3f, () => { if (gen == _throwGen) LetGameThrow(false); }, CounterStrikeSharp.API.Modules.Timers.TimerFlags.STOP_ON_MAPCHANGE);
        _roundNadeMoneyPerBot.Clear();
        foreach (var bot in Utilities.FindAllEntitiesByDesignerName<CCSPlayerController>("cs_player_controller"))
        {
            if (!bot.IsValid || !bot.IsBot) continue;
            var money = bot.InGameMoneyServices;
            if (money == null) continue;
            _roundNadeMoneyPerBot[(uint)bot.Index] = Math.Max(0, money.Account);
        }
        return HookResult.Continue;
    }

    // * Checks whether a bot still has enough freeze-end money for a grenade
    private bool HasLockedNadeMoney(uint botIdx, int cost)
        => _roundNadeMoneyPerBot.TryGetValue(botIdx, out int availableMoney)
            && availableMoney >= cost;

    // * Charges a grenade against the bot's freeze-end money allowance
    private void SpendLockedNadeMoney(uint botIdx, int cost)
    {
        if (!_roundNadeMoneyPerBot.TryGetValue(botIdx, out int availableMoney)) return;
        _roundNadeMoneyPerBot[botIdx] = Math.Max(0, availableMoney - cost);
    }

    // * Stops grenade processing after the round ends
    private HookResult OnRoundEnd(EventRoundEnd @event, GameEventInfo info)
    {
        _roundOver = true;
        if (++_costRounds % 5 == 0) foreach (string line in _cost.Report()) Server.PrintToConsole("[HumanNades] " + line);
        return HookResult.Continue;
    }

    // A dead player makes no more sound, so drop their event state immediately
    // * Removes sound information retained for a dead player
    private HookResult OnPlayerDeath(EventPlayerDeath @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player != null && player.IsValid)
        {
            _plantingBots.Remove((uint)player.Index);
            ForgetPlayer((uint)player.Index);
        }
        return HookResult.Continue;
    }

    // Drop all per-player and per-slot caches when a player disconnects
    private HookResult OnPlayerDisconnect(EventPlayerDisconnect @event, GameEventInfo info)
    {
        var player = @event.Userid;
        if (player != null && player.IsValid)
        {
            uint idx = (uint)player.Index;
            _plantingBots.Remove(idx);
            _replayBots.Remove(idx);
            _smokeCooldownBots.Remove(idx);
            _poorBots.Remove(idx);
            _botLastFireTime.Remove(idx);
            _botInFlashZone.Remove(idx);
            _botFlashRatioWindow.Remove(idx);
            _roundSpendPerBot.Remove(idx);
            _roundNadeMoneyPerBot.Remove(idx);
            _roundCountByBot.Remove(idx);
            ForgetPlayer(idx);
            ForgetListener(player.Slot);
        }
        return HookResult.Continue;
    }

    // * Determines whether the current round is a pistol round
    private bool IsPistolRound()
    {
        try
        {
            var gameRules = Utilities
                .FindAllEntitiesByDesignerName<CCSGameRulesProxy>("cs_gamerules")
                .FirstOrDefault()?.GameRules;
            if (gameRules == null) return false;

            int played    = gameRules.TotalRoundsPlayed;
            int maxRounds = ConVar.Find("mp_maxrounds")?.GetPrimitiveValue<int>() ?? 24;
            if (maxRounds   <= 0) maxRounds   = 24;

            int half   = maxRounds / 2;

            return played == 0
                || played == half;
        }
        catch { return false; }
    }

    // * Calculates the grenade spending cap for the current round
    private int GetRoundSpendCap(bool isCT, bool isPoor)
    {
        if (IsPistolRound()) return 800;
        // Poor bots get a lower spend cap
        if (isPoor) return 500;

        var costTable = isCT ? CostCT : CostT;
        int cap = costTable["flash"]
                + costTable["smoke"]
                + costTable["he"]
                + costTable["molotov"];
        return cap;
    }
    // ═══════════════════════════════════════════════════════════
    //  Tick
    // ═══════════════════════════════════════════════════════════

    // * Schedules periodic information, zone, and cooldown maintenance
    private void OnTick()
    {
        _tick++;
        if (_botNadesMode == "off")
        {
            if (_tick % 256 == 0) PruneCooldowns();
            return;
        }
        if (_tick % 4   == 0) CheckBotZones();
        if (_tick % 256 == 0) PruneCooldowns();
    }
}
