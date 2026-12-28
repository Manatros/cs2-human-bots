using BotCost;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;

namespace HumanBots;

// Every handler of the plugin runs through the meter, so the log can answer whether the bots cost frames.
public sealed partial class HumanBotsPlugin
{
    private readonly CostMeter _cost = new();

    private void On<T>(GameEventHandler<T> handler, HookMode mode = HookMode.Post) where T : GameEvent
    {
        string name = typeof(T).Name;
        bool phase = typeof(T) == typeof(EventRoundStart) || typeof(T) == typeof(EventRoundEnd) || typeof(T) == typeof(EventRoundFreezeEnd) || typeof(T) == typeof(EventPlayerDeath);
        bool fight = typeof(T) == typeof(EventWeaponFire) || typeof(T) == typeof(EventPlayerHurt);
        RegisterEventHandler<T>((e, info) =>
        {
            int tick = Server.TickCount;
            if (fight) _cost.Fight(tick);
            if (phase) _cost.Mark(name[5..]);
            long began = _cost.Begin(tick);
            try { return handler(e, info); }
            finally { _cost.End(name, began); }
        }, mode);
    }

    private void Measured(string name, Action work)
    {
        long began = _cost.Begin(Server.TickCount);
        try { work(); }
        finally { _cost.End(name, began); }
    }
}
