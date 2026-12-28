using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Memory;

namespace HumanBots;

// CS2-Bot-Improver patches the server so bots hear every sound on the map and notice every visible enemy at once.
// "fair" writes the original Valve bytes back while HumanBots is active: normal hearing range, normal attention.
// A field of view of a human replaces the 360 degree search view.
public sealed partial class HumanBotsPlugin
{
    // Unfair CS2-Bot-Improver (BotAI) server patches reverted in "fair" mode so bots only use human-legal info & aim rules:
    // - No global hearing of footsteps/gunfire, bomb pickups, or bomb beeps
    // - No instant global knowledge of planted bombsite without seeing/hearing
    // - No 360-degree always-noticing vision bypass
    // - No sniper spread/zoom bypasses or shooting without steady view
    private static readonly string[] SensePatches =
    [
        "OnAudibleEvent_GlobalHearRange",
        "BombPickup_CT_GlobalHearRange",
        "BombBeep_CT_GlobalHearRange",
        "OnBombPlanted_AllBotsLearnSite",
        "IsNoticable_AlwaysTrue",
        "AttackState_SkipSniperSpreadCheck",
        "AttackState_SkipZoomFireShortcut",
        "AttackState_SkipSteadyFireShortcut",
        // §5.3 A/B proven: these 5 BotAI dodge/approach overrides caused ~3x more pathfinder standing spins (1044 vs 347).
        "AttackState_DodgeChance100_Always",
        "Vision_AlwaysWatchApproachPoints",
        "Vision_ApproachBody_SkipSkillCheck",
        "Vision_ApproachBody_SkipHidingSpotCheck",
        "Vision_AlwaysEnterApproachBody"
    ];

    private sealed class SensePatch
    {
        public required string Name { get; init; }
        public required nint Address { get; init; }
        public required byte[] Original { get; init; }
        public required byte[] Patched { get; init; }
        public bool Fair { get; set; }
    }

    private List<SensePatch>? _senses;
    private bool _fairSenses = true;

    [ConsoleCommand("humanbots_senses", "Bot hearing and sight: humanbots_senses fair|upstream")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdSenses(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        if (cmd.ArgCount >= 2)
        {
            string arg = cmd.GetArg(1).Trim().ToLowerInvariant();
            if (arg is not ("fair" or "upstream")) { Answer(cmd, "Usage: humanbots_senses fair|upstream"); return; }
            _fairSenses = arg == "fair";
            ApplySenses();
        }
        Answer(cmd, $"[HumanBots] senses={(_fairSenses ? "fair" : "upstream")} ({_senses?.Count(s => s.Fair) ?? 0}/{SensePatches.Length} patches reverted)");
    }

    // Runs every round: a reloaded BotAI patches again.
    private void ApplySenses()
    {
        bool fair = _fairSenses && IsEnabled;
        try
        {
            _senses ??= FindSensePatches();
            int changed = 0;
            foreach (var s in _senses)
            {
                var now = new byte[s.Original.Length];
                Marshal.Copy(s.Address, now, 0, now.Length);
                var want = fair ? s.Original : s.Patched;
                s.Fair = fair;
                if (now.AsSpan().SequenceEqual(want)) continue;
                // Anything else than the two known states belongs to somebody else.
                if (!now.AsSpan().SequenceEqual(s.Original) && !now.AsSpan().SequenceEqual(s.Patched)) { s.Fair = false; continue; }
                CodeMemory.Write(s.Address, want);
                changed++;
            }
            if (changed > 0) Log($"senses {(fair ? "fair" : "upstream")}: {changed} of {SensePatches.Length} patches changed");
        }
        catch (Exception ex)
        {
            _senses ??= [];
            Log($"WARNING senses not changed: {ex.Message}");
        }
        // Horizontal and vertical view of a 16:9 player. Also replaces the 360 degree view of a fake defuse.
        Server.ExecuteCommand(fair ? "css_bot_fov 106 74" : "css_bot_fov native");
    }

    // Test numbers: how often somebody dies to an enemy outside his view. Bots with eyes in their back hardly ever do.
    private int _deaths, _deathsFromBehind, _notices, _noticesFromBehind;
    private readonly HashSet<int> _noticing = new();

    private void NoteDeathAngle(CCSPlayerController victim, CCSPlayerController attacker)
    {
        if (!victim.IsBot || AngleTo(victim, attacker) is not { } angle) return;
        _deaths++;
        if (angle > 90f) _deathsFromBehind++;
    }

    private void NoteSight(CCSPlayerController bot, CCSBot brain)
    {
        if (!brain.IsEnemyVisible) { _noticing.Remove(bot.Slot); return; }
        if (!_noticing.Add(bot.Slot) || brain.Enemy.Value?.Controller.Value?.As<CCSPlayerController>() is not { IsValid: true } enemy
            || AngleTo(bot, enemy) is not { } angle) return;
        _notices++;
        if (angle > 90f) _noticesFromBehind++;
    }

    private float? AngleTo(CCSPlayerController from, CCSPlayerController to)
    {
        if (PositionOf(from) is not { } a || PositionOf(to) is not { } b || EyeYawOf(from) is not { } yaw) return null;
        float d = MathF.Atan2(b.Y - a.Y, b.X - a.X) * 180f / MathF.PI - yaw;
        return MathF.Abs(MathF.IEEERemainder(d, 360f));
    }

    // One line at startup. Without this data nothing can be reverted, and a patched server would keep its global hearing unnoticed.
    private void CheckSenseData()
    {
        string problem;
        try
        {
            string file = Path.Combine(ModuleDirectory, "..", "BotAI", "gamedata.json");
            if (!File.Exists(file)) problem = "BotAI/gamedata.json not found";
            else
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                string os = OperatingSystem.IsWindows() ? "windows" : "linux";
                var missing = SensePatches.Where(n => !doc.RootElement.TryGetProperty(n, out var e) || !e.TryGetProperty(os, out _)).ToList();
                if (missing.Count == 0) return;
                problem = $"BotAI/gamedata.json has no {os} entry for {string.Join(", ", missing)}";
            }
        }
        catch (Exception ex) { problem = $"BotAI/gamedata.json not readable ({ex.Message})"; }
        Log($"WARNING senses: {problem}. Fair senses cannot be verified; if the server is patched, bots keep hearing the whole map.");
    }

    private List<SensePatch> FindSensePatches()
    {
        var found = new List<SensePatch>();
        string file = Path.Combine(ModuleDirectory, "..", "BotAI", "gamedata.json");
        if (!File.Exists(file)) return found; // no BotAI, nothing to revert
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        string os = OperatingSystem.IsWindows() ? "windows" : "linux";
        string server = Addresses.ServerPath;
        byte[]? image = null;
        foreach (string name in SensePatches)
        {
            if (!doc.RootElement.TryGetProperty(name, out var e) || !e.TryGetProperty(os, out var v)) continue;
            var signature = CodeMemory.Parse(v.GetProperty("signature").GetString()!);
            var patch = CodeMemory.Parse(v.GetProperty("patch").GetString()!).Select(b => b!.Value).ToArray();
            int offset = v.GetProperty("offset").GetInt32();

            // The running code holds the patch, so the signature is searched with the patched bytes in place.
            var live = signature.ToList();
            while (live.Count < offset + patch.Length) live.Add(null);
            for (int i = 0; i < patch.Length; i++) live[offset + i] = patch[i];
            nint at = NativeAPI.FindSignature(server, CodeMemory.Format(live));
            if (at == 0) at = NativeAPI.FindSignature(server, CodeMemory.Format(signature)); // BotAI did not patch it
            // Jump distances are wildcards in the game data. The file on disk still has them.
            image ??= File.ReadAllBytes(server);
            int pos = CodeMemory.FindUnique(image, signature);
            if (at == 0 || pos < 0) { Log($"WARNING senses: {name} not found, it stays as it is"); continue; }
            found.Add(new SensePatch { Name = name, Address = at + offset, Original = image.AsSpan(pos + offset, patch.Length).ToArray(), Patched = patch });
        }
        return found;
    }

    private void RestoreSenses()
    {
        if (_senses is not { Count: > 0 }) return;
        bool was = _fairSenses;
        _fairSenses = false;
        ApplySenses();
        _fairSenses = was;
    }
}

internal static partial class CodeMemory
{
    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool VirtualProtect(nint address, nuint size, uint protect, out uint old);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool FlushInstructionCache(nint process, nint address, nuint size);

    [LibraryImport("libc", SetLastError = true)]
    private static partial int mprotect(nint address, nuint size, int protect);

    public static byte?[] Parse(string pattern) => pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Select(t => t.StartsWith('?') ? (byte?)null : byte.Parse(t, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();

    public static string Format(IEnumerable<byte?> bytes) => string.Join(' ', bytes.Select(b => b?.ToString("X2") ?? "?"));

    // -1 when the pattern is missing or not unique.
    public static int FindUnique(ReadOnlySpan<byte> data, byte?[] pattern)
    {
        // Longest run without wildcards first, then the rest is compared.
        int start = 0, length = 0;
        for (int i = 0; i < pattern.Length;)
        {
            int j = i;
            while (j < pattern.Length && pattern[j] != null) j++;
            if (j - i > length) (start, length) = (i, j - i);
            i = j + 1;
        }
        if (length == 0) return -1;
        var anchor = new byte[length];
        for (int i = 0; i < length; i++) anchor[i] = pattern[start + i]!.Value;
        int hit = -1;
        for (int from = 0; from < data.Length;)
        {
            int at = data[from..].IndexOf(anchor);
            if (at < 0) break;
            int begin = from + at - start;
            from += at + 1;
            if (begin < 0 || begin + pattern.Length > data.Length) continue;
            bool same = true;
            for (int i = 0; i < pattern.Length && same; i++) same = pattern[i] is not { } b || data[begin + i] == b;
            if (!same) continue;
            if (hit >= 0) return -1;
            hit = begin;
        }
        return hit;
    }

    public static void Write(nint address, byte[] bytes)
    {
        if (OperatingSystem.IsWindows())
        {
            if (!VirtualProtect(address, (nuint)bytes.Length, 0x40, out uint old)) throw new InvalidOperationException($"VirtualProtect failed ({Marshal.GetLastPInvokeError()})");
            Marshal.Copy(bytes, 0, address, bytes.Length);
            FlushInstructionCache(-1, address, (nuint)bytes.Length);
            VirtualProtect(address, (nuint)bytes.Length, old, out _);
            return;
        }
        nint page = Environment.SystemPageSize, first = address & ~(page - 1), end = (address + bytes.Length + page - 1) & ~(page - 1);
        if (mprotect(first, (nuint)(end - first), 7) != 0) throw new InvalidOperationException($"mprotect failed ({Marshal.GetLastPInvokeError()})");
        Marshal.Copy(bytes, 0, address, bytes.Length);
        mprotect(first, (nuint)(end - first), 5); // code pages are read + execute
    }
}
