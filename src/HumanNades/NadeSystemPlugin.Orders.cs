using System;
using System.Globalization;
using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;

namespace NadeSystem;

// HumanNades: another plugin can order one certain lineup, e.g. the smokes of an execute.
public partial class NadeSystemPlugin
{
    // Teams with planned grenades need fewer random ones. Index 2 = T, 3 = CT.
    private readonly float[] _preparationShare = [1f, 1f, 1f, 1f];

    private void CmdNadesPrep(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null) return;
        string side = info.ArgCount >= 3 ? info.GetArg(1).ToLowerInvariant() : "";
        if (side is not ("t" or "ct") || !int.TryParse(info.GetArg(2), NumberStyles.Integer, CultureInfo.InvariantCulture, out int percent)) { Server.PrintToConsole("[HumanNades] Usage: bot_nades_prep <t|ct> <percent>"); return; }
        _preparationShare[side == "ct" ? 3 : 2] = Math.Clamp(percent / 100f, 0f, 2f);
    }

    // bot_nades_throw <slot> <lineup id> [reason]
    private void CmdNadesThrow(CCSPlayerController? player, CommandInfo info)
    {
        if (player != null) return; // server console and plugins only
        if (info.ArgCount < 3 || !int.TryParse(info.GetArg(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int slot) || slot < 0 || slot >= Server.MaxPlayers || info.GetArg(2).Length == 0)
        {
            Server.PrintToConsole("[HumanNades] Usage: bot_nades_throw <slot> <lineup id> [reason]");
            return;
        }
        string id = info.GetArg(2), reason = info.ArgCount > 3 ? info.GetArg(3) : "order";
        string? refused = ThrowOrdered(slot, id, reason, out string type);
        Server.PrintToConsole($"[HumanNades] order slot={slot} type={type} reason={reason} result={refused ?? "ok"} id={id}");
    }

    // The same rules as for every other throw: at the spot, facing the right way, with money and within the limits.
    // Only the random decision is missing. A bot whose round is set to "off" may still do what the team needs, with the limits of "less".
    private string? ThrowOrdered(int slot, string id, string reason, out string type)
    {
        type = "-";
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (_roundOver || bot is not { IsValid: true, IsBot: true, PawnIsAlive: true } || bot.HasBeenControlledByPlayerThisRound) return "bot";
        if (FindMapGrenade(id) is not { } g) return "unknown";
        type = g.GrenadeType;
        if (type == "decoy") return "type";
        if (GetActiveLivePawn(bot) is not { AbsOrigin: { } pos } pawn) return "bot";
        float dx = pos.X - g.ProjectilePosition.X, dy = pos.Y - g.ProjectilePosition.Y, dz = pos.Z + EyeZOf(pawn) - g.ProjectilePosition.Z;
        if (!HumanNadeRules.IsHarmfulHandRange(type, dx, dy, dz)) return "zone";
        if (!FacesThrowDirection(pawn, g)) return "facing";
        if (HumanNadeRules.IsHarmfulType(type) && !HarmfulThrowIsSafe(bot, pawn, g, Utilities.GetPlayers())) return "unsafe_self";
        uint index = (uint)bot.Index;
        if (_replayBots.Contains(index)) return "busy";
        if (IsOnCooldown(g.Id)) return "cooldown";
        var at = g.LandingPosition;
        if (type == "smoke" && _cooldowns.Where(c => c.ExpiresAt > Server.CurrentTime).Select(c => FindMapGrenade(c.GrenadeId, "smoke"))
                .Any(s => s != null && Dist3D(at.X, at.Y, at.Z, s.LandingPosition.X, s.LandingPosition.Y, s.LandingPosition.Z) < 100f)) return "covered";

        string mode = _botNadesMode;
        if (mode == "off") _botNadesMode = "less";
        _throwReason = reason;
        _flashHeld = null;
        try { TryReplay(bot, g, Utilities.GetPlayers()); }
        finally { _botNadesMode = mode; }
        return _replayBots.Contains(index) ? null : _flashHeld ?? "limit_or_money";
    }
}
