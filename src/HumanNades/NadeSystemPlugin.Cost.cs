// SPDX-License-Identifier: AGPL-3.0-only
// Added by Manatros, 2026-12: measures what the plugin costs per server tick.
using System;
using BotCost;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Events;

namespace NadeSystem;

public partial class NadeSystemPlugin
{
    private readonly CostMeter _cost = new();
    private int _costRounds;

    private void On<T>(GameEventHandler<T> handler) where T : GameEvent
    {
        string name = typeof(T).Name;
        bool fight = typeof(T) == typeof(EventWeaponFire) || typeof(T) == typeof(EventPlayerHurt);
        RegisterEventHandler<T>((e, info) =>
        {
            int tick = Server.TickCount;
            if (fight) _cost.Fight(tick);
            long began = _cost.Begin(tick);
            try { return handler(e, info); }
            finally { _cost.End(name, began); }
        });
    }

    private void Measured(string name, Action work)
    {
        long began = _cost.Begin(Server.TickCount);
        try { work(); }
        finally { _cost.End(name, began); }
    }
}
