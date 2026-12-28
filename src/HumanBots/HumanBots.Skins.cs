using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;

namespace HumanBots;

// HumanSkins is a separate plugin (AGPL-3.0) and gives every bot the skins of its rank. It only gets the rank, as a server command.
public sealed partial class HumanBotsPlugin
{
    private bool _skinRanksSent;

    private static bool HasHumanSkins(string moduleDirectory) => File.Exists(Path.Combine(moduleDirectory, "..", "BotRandomizer", "HUMANSKINS"));

    // One frame later all handlers of the round start are through and every bot has its identity.
    [GameEventHandler]
    public HookResult OnRoundStartSkins(EventRoundStart @event, GameEventInfo info)
    {
        if (HasHumanSkins(ModuleDirectory)) Server.NextFrame(SendRanksToSkins);
        return HookResult.Continue;
    }

    private void SendRanksToSkins()
    {
        if (!IsEnabled)
        {
            if (_skinRanksSent) Server.ExecuteCommand("bot_skins_rank reset");
            _skinRanksSent = false;
            return;
        }
        foreach (var bot in GetBots())
        {
            if (!_identities.TryGetValue(bot.Slot, out var id)) continue;
            Server.ExecuteCommand($"bot_skins_rank {bot.Slot} {RankOf(id).Elo}");
            _skinRanksSent = true;
        }
    }
}
