using System.Reflection;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Timers;
using Vector3 = System.Numerics.Vector3;

namespace HumanBots;

internal enum BotResource { View, Movement, Fire, Weapon }

internal enum ArbPriority { Tactics = 10, Combat = 20, EmergencyReflex = 30, Objective = 40 }

internal sealed record ResourceLease(int Slot, BotResource Resource, ArbPriority Priority, string Owner, float ExpiresAt, Action? OnLost);

// One owner per bot and resource. A request wins against equal or lower priority; the loser's OnLost
// callback undoes its engine-side override before the new owner starts its own.
internal sealed class ResourceArbiter
{
    private readonly Dictionary<(int Slot, BotResource Resource), ResourceLease> _leases = new();

    public int Preemptions { get; private set; }
    public int Denials { get; private set; }
    public int Expirations { get; private set; }

    public bool HasOwner(int slot, BotResource resource, string owner, float now) =>
        _leases.TryGetValue((slot, resource), out var lease) && lease.Owner == owner && now < lease.ExpiresAt;

    public bool CanAcquire(int slot, BotResource resource, ArbPriority priority, float now)
    {
        if (!_leases.TryGetValue((slot, resource), out var held) || now >= held.ExpiresAt || priority >= held.Priority) return true;
        Denials++;
        return false;
    }

    public bool TryAcquire(int slot, BotResource resource, ArbPriority priority, string owner, float ttl, float now, Action? onLost = null)
    {
        if (!CanAcquire(slot, resource, priority, now)) return false;
        var key = (slot, resource);
        if (_leases.Remove(key, out var old) && old.Owner != owner)
        {
            if (now < old.ExpiresAt) Preemptions++; else Expirations++;
            old.OnLost?.Invoke();
        }
        _leases[key] = new ResourceLease(slot, resource, priority, owner, now + Math.Max(0.01f, ttl), onLost);
        return true;
    }

    // Only the owner can give a lease back, so a late timer never frees somebody else's lock.
    public void Release(int slot, BotResource resource, string owner)
    {
        var key = (slot, resource);
        if (_leases.TryGetValue(key, out var held) && held.Owner == owner) _leases.Remove(key);
    }

    public void ReleaseSlot(int slot)
    {
        foreach (var resource in Enum.GetValues<BotResource>()) _leases.Remove((slot, resource));
    }

    // Safety net for overrides whose own timer never fired.
    public void Expire(float now)
    {
        List<ResourceLease>? expired = null;
        foreach (var lease in _leases.Values)
            if (now >= lease.ExpiresAt) (expired ??= []).Add(lease);
        if (expired == null) return;
        foreach (var lease in expired)
        {
            var key = (lease.Slot, lease.Resource);
            // An earlier callback may already have released or replaced this lease.
            if (!_leases.TryGetValue(key, out var current) || !ReferenceEquals(current, lease)) continue;
            _leases.Remove(key);
            Expirations++;
            lease.OnLost?.Invoke();
        }
    }

    public void Clear() => _leases.Clear();

    public IReadOnlyList<ResourceLease> Snapshot() => _leases.Values.OrderBy(l => l.Slot).ThenBy(l => l.Resource).ToList();
}

// BotController methods that are newer than 0.9.2. They are looked up by name and signature on the loaded
// interface, so a missing one is a plain "false" here and never a MissingMethodException.
internal sealed class OptionalBotCtrl(Action<string, int, Exception> warn)
{
    private const int GiveUpAfter = 6; // failures without a single success: present in the interface, but not implemented

    private sealed class Entry
    {
        public MethodInfo? Method { get; init; }
        public int Failures { get; set; }
        public bool Worked { get; set; }
        public bool Usable => Method != null && (Worked || Failures < GiveUpAfter);
    }

    private static readonly (string Key, string Method, Type[] Args)[] Known =
    [
        ("StartLookAt", "StartLookAt", [typeof(int), typeof(float), typeof(float), typeof(float)]),
        ("StopLookAt", "StopLookAt", [typeof(int), typeof(long)]),
        ("StartViewControl", "StartViewControl", [typeof(int), typeof(float), typeof(float)]),
        ("UpdateViewControl", "UpdateViewControl", [typeof(int), typeof(long), typeof(float), typeof(float)]),
        ("StopViewControl", "StopViewControl", [typeof(int), typeof(long)]),
        ("AcquireLock(kind)", "AcquireLock", [typeof(int), typeof(LockKind)]),
        ("AcquireLock(target)", "AcquireLock", [typeof(int), typeof(LockTarget)]),
        ("ReleaseLock", "ReleaseLock", [typeof(int), typeof(long)]),
        ("AcquireBuyPlan", "AcquireBuyPlan", [typeof(int), typeof(string)]),
        ("ReleaseBuyPlan", "ReleaseBuyPlan", [typeof(int), typeof(long)]),
        ("SendVoiceFrame", "SendVoiceFrame",
        [
            typeof(int), typeof(int), typeof(ulong), typeof(byte[]), typeof(int), typeof(int), typeof(float), typeof(int),
            typeof(int), typeof(int), typeof(uint), typeof(uint[]), typeof(int), typeof(int), typeof(int)
        ]),
    ];

    private readonly Dictionary<string, Entry> _entries = new();
    private IBotControllerApi? _target;

    public bool CanLookAt => Usable("StartLookAt") && (Usable("StopLookAt") || Usable("StopViewControl"));
    public bool CanControlView => Usable("StartViewControl") && Usable("StopViewControl");
    public bool CanOwnLocks => Usable("AcquireLock(target)") && Usable("ReleaseLock");
    public bool CanOwnBuyPlans => Usable("AcquireBuyPlan") && Usable("ReleaseBuyPlan");

    // Returns true when a new BotController instance was inspected.
    public bool Bind(IBotControllerApi? api)
    {
        if (ReferenceEquals(api, _target)) return false;
        _target = api;
        _entries.Clear();
        if (api == null) return false;
        foreach (var (key, name, args) in Known)
        {
            MethodInfo? method = null;
            try { method = typeof(IBotControllerApi).GetMethod(name, args) ?? api.GetType().GetMethod(name, args); }
            catch (Exception ex) { warn($"reflection {key}", -1, ex); }
            _entries[key] = new Entry { Method = method };
        }
        return true;
    }

    public string Describe()
    {
        if (_target == null) return "BotController not available";
        string List(bool found)
        {
            var names = Known.Where(k => (_entries[k.Key].Method != null) == found)
                .Select(k => k.Key + (found && !_entries[k.Key].Usable ? " (inactive)" : "")).ToList();
            return names.Count > 0 ? string.Join(", ", names) : "none";
        }
        return $"optional methods found: {List(true)} | missing (fallback active): {List(false)}";
    }

    public bool TryStartLookAt(int slot, float x, float y, float z, out long token) => Acquire("StartLookAt", slot, out token, slot, x, y, z);

    public bool StopLookAt(int slot, long token) =>
        Usable("StopLookAt") ? Call("StopLookAt", slot, slot, token) : Call("StopViewControl", slot, slot, token);

    public bool TryStartViewControl(int slot, float pitch, float yaw, out long token) => Acquire("StartViewControl", slot, out token, slot, pitch, yaw);
    public bool UpdateViewControl(int slot, long token, float pitch, float yaw) => Call("UpdateViewControl", slot, slot, token, pitch, yaw);
    public bool StopViewControl(int slot, long token) => Call("StopViewControl", slot, slot, token);

    public bool TryAcquireLock(int slot, LockKind kind, out long token) => Acquire("AcquireLock(kind)", slot, out token, slot, kind);
    public bool TryAcquireLock(int slot, LockTarget target, out long token) => Acquire("AcquireLock(target)", slot, out token, slot, target);
    public bool ReleaseLock(int slot, long token) => Call("ReleaseLock", slot, slot, token);

    public bool TryAcquireBuyPlan(int slot, string aliases, out long token) => Acquire("AcquireBuyPlan", slot, out token, slot, aliases);
    public bool ReleaseBuyPlan(int slot, long token) => Call("ReleaseBuyPlan", slot, slot, token);

    // Raw pass-through for voice packets; returns the native status, or null when the call is not available.
    public int? SendVoiceFrame(int recipientSlot, int senderClient, ulong senderXuid, byte[] audio, int audioBytes, int sampleRate,
        float voiceLevel, int sequenceBytes, int sectionNumber, int uncompressedSampleOffset, uint numPackets, uint[] packetOffsets,
        int packetOffsetCount, int tick, int audibleMask) =>
        Invoke("SendVoiceFrame", recipientSlot, recipientSlot, senderClient, senderXuid, audio, audioBytes, sampleRate, voiceLevel,
            sequenceBytes, sectionNumber, uncompressedSampleOffset, numPackets, packetOffsets, packetOffsetCount, tick, audibleMask) as int?;

    private bool Usable(string key) => _target != null && _entries.TryGetValue(key, out var e) && e.Usable;

    private bool Acquire(string key, int slot, out long token, params object[] args)
    {
        token = Invoke(key, slot, args) is long id && id > 0 ? id : 0;
        if (_entries.TryGetValue(key, out var e))
        {
            if (token > 0) e.Worked = true; else e.Failures++;
        }
        return token > 0;
    }

    private bool Call(string key, int slot, params object[] args) => Invoke(key, slot, args) is true;

    private object? Invoke(string key, int slot, params object[] args)
    {
        if (!Usable(key)) return null;
        try { return _entries[key].Method!.Invoke(_target, BindingFlags.DoNotWrapExceptions, null, args, null); }
        catch (Exception ex) { warn(key, slot, ex); return null; }
    }
}

public sealed partial class HumanBotsPlugin
{
    private const string OwnHold = "hold";
    private const string OwnStep = "side_step";
    private const string OwnCrouch = "crouch";
    private const string OwnKnife = "knife_sprint";
    private const string OwnReload = "reload_cancel";
    private const string OwnTrigger = "trigger_discipline";
    private const string OwnBurst = "burst_pause";
    private const string OwnBrake = "counter_strafe";
    private const string OwnObjective = "objective";
    private const string OwnView = "view";
    private const float LeaseSlack = 0.6f; // the override's own timer normally ends it first

    private static readonly BotResource[] ObjectiveResources = [BotResource.Movement, BotResource.Weapon, BotResource.Fire, BotResource.View];

    private readonly ResourceArbiter _arbiter = new();
    private OptionalBotCtrl? _optionalCtrl;
    private OptionalBotCtrl Optional => _optionalCtrl ??= new OptionalBotCtrl(WarnApi);

    private void RegisterArbiter()
    {
        On<EventBombAbortplant>((e, _) => { ReleaseObjective(e.Userid); return HookResult.Continue; });
        On<EventBombAbortdefuse>((e, _) => { AbortDefuse(e.Userid); return HookResult.Continue; });
    }

    private void BindOptionalApi()
    {
        if (Optional.Bind(_api)) Log($"BotController API v{ReadApiVersion()}: {Optional.Describe()}");
    }

    private string ReadApiVersion()
    {
        try { return _api?.ApiVersion.ToString() ?? "-"; }
        catch (Exception ex) { WarnApi("ApiVersion", -1, ex); return "?"; }
    }

    private static ArbPriority HoldPriority(HoldKind kind) => kind switch
    {
        HoldKind.Save => ArbPriority.Objective,
        HoldKind.FakePlant or HoldKind.FakeDefuse or HoldKind.Bait => ArbPriority.Combat,
        _ => ArbPriority.Tactics
    };

    // ---- plant and defuse: nothing tactical may touch the bot meanwhile ----

    private void ReserveObjective(BotRoundState st, float seconds)
    {
        float now = Server.CurrentTime;
        foreach (var resource in ObjectiveResources)
            _arbiter.TryAcquire(st.Slot, resource, ArbPriority.Objective, OwnObjective, seconds, now);
    }

    private void ReleaseObjective(int slot)
    {
        foreach (var resource in ObjectiveResources) _arbiter.Release(slot, resource, OwnObjective);
    }

    private void ReleaseObjective(CCSPlayerController? player)
    {
        if (player != null && player.IsValid) ReleaseObjective(player.Slot);
    }

    // ---- weapon lock: owned token on newer BotController builds, the shared lock on 0.9.2 ----

    private bool LockWeapon(BotRoundState st, LockTarget target, ArbPriority priority, string owner, float seconds, Action onLost)
    {
        if (_api == null) return false;
        float now = Server.CurrentTime;
        // Takes the lease first: a preempted owner unlocks in its callback, which must not hit the new lock.
        if (!_arbiter.TryAcquire(st.Slot, BotResource.Weapon, priority, owner, seconds + LeaseSlack, now, onLost)) return false;
        bool locked = false;
        try
        {
            st.WeaponLockToken = 0;
            if (Optional.CanOwnLocks && Optional.TryAcquireLock(st.Slot, target, out long token)) { st.WeaponLockToken = token; locked = true; }
            else locked = _api.Lock(st.Slot, target);
        }
        catch (Exception ex) { WarnApi($"Lock/{owner}", st.Slot, ex); }
        if (!locked) _arbiter.Release(st.Slot, BotResource.Weapon, owner);
        return locked;
    }

    private void UnlockWeapon(BotRoundState st, string owner)
    {
        _arbiter.Release(st.Slot, BotResource.Weapon, owner);
        long token = st.WeaponLockToken;
        st.WeaponLockToken = 0;
        if (token != 0) Optional.ReleaseLock(st.Slot, token);
        else _api?.Unlock(st.Slot, LockKind.Weapon);
    }

    // ---- view control (needs a BotController newer than 0.9.2) ----

    private bool StartLook(BotRoundState st, Vector3 target, float seconds, ArbPriority priority)
    {
        if (_api == null || !Optional.CanLookAt) return false;
        float now = Server.CurrentTime;
        if (!_arbiter.CanAcquire(st.Slot, BotResource.View, priority, now)) return false;
        StopView(st);
        if (!Optional.TryStartLookAt(st.Slot, target.X, target.Y, target.Z, out long token)) return false;
        HoldView(st, token, lookAt: true, seconds, priority, now);
        return true;
    }

    // Turns in a few steps instead of one snap. Without UpdateViewControl the final angle is set directly.
    private bool StartTurn(BotRoundState st, float fromYaw, float toYaw, float turnTime, float seconds, ArbPriority priority)
    {
        if (_api == null || !Optional.CanControlView) return false;
        float now = Server.CurrentTime;
        if (!_arbiter.CanAcquire(st.Slot, BotResource.View, priority, now)) return false;
        StopView(st);
        const int steps = 5;
        float delta = NormalizeYaw(toYaw - fromYaw);
        if (!Optional.TryStartViewControl(st.Slot, 4f, NormalizeYaw(fromYaw + delta / steps), out long token)) return false;
        HoldView(st, token, lookAt: false, seconds, priority, now);

        int gen = _roundGen;
        for (int i = 2; i <= steps; i++)
        {
            float yaw = NormalizeYaw(fromYaw + delta * i / steps);
            AddTimer(turnTime * (i - 1) / steps, () =>
            {
                if (gen != _roundGen || st.ViewToken != token) return;
                if (Optional.UpdateViewControl(st.Slot, token, 4f, yaw)) return;
                // No update call: restart once at the target angle.
                float left = st.ViewUntil - Server.CurrentTime;
                StopView(st);
                if (left > 0.05f && Optional.TryStartViewControl(st.Slot, 4f, NormalizeYaw(toYaw), out long direct))
                    HoldView(st, direct, lookAt: false, left, priority, Server.CurrentTime);
            }, TimerFlags.STOP_ON_MAPCHANGE);
        }
        return true;
    }

    private void HoldView(BotRoundState st, long token, bool lookAt, float seconds, ArbPriority priority, float now)
    {
        st.ViewToken = token;
        st.ViewIsLookAt = lookAt;
        st.ViewUntil = now + seconds;
        _arbiter.TryAcquire(st.Slot, BotResource.View, priority, OwnView, seconds + LeaseSlack, now, () => StopView(st));
        int gen = _roundGen;
        AddTimer(seconds, () =>
        {
            if (gen == _roundGen && st.ViewToken == token) StopView(st);
        }, TimerFlags.STOP_ON_MAPCHANGE);
    }

    private void StopView(BotRoundState st)
    {
        long token = st.ViewToken;
        if (token == 0) return;
        st.ViewToken = 0;
        st.ViewUntil = 0f;
        _arbiter.Release(st.Slot, BotResource.View, OwnView);
        if (st.ViewIsLookAt) Optional.StopLookAt(st.Slot, token);
        else Optional.StopViewControl(st.Slot, token);
    }

    private static float NormalizeYaw(float yaw)
    {
        yaw %= 360f;
        return yaw > 180f ? yaw - 360f : yaw < -180f ? yaw + 360f : yaw;
    }

    // ---- diagnostics ----

    [ConsoleCommand("humanbots_arbiter", "Show detected BotController capabilities and active bot resource locks")]
    [CommandHelper(whoCanExecute: CommandUsage.CLIENT_AND_SERVER)]
    public void CmdArbiter(CCSPlayerController? caller, CommandInfo cmd)
    {
        if (!IsAuthorized(caller, cmd)) return;
        ResolveApi();
        Answer(cmd, $"[HumanBots] BotController API v{ReadApiVersion()} | {Optional.Describe()}");
        float now = Server.CurrentTime;
        var leases = _arbiter.Snapshot();
        Answer(cmd, $"[HumanBots] active locks: {leases.Count} | preempted={_arbiter.Preemptions} denied={_arbiter.Denials} expired={_arbiter.Expirations}");
        foreach (var l in leases)
            Answer(cmd, FormattableString.Invariant($"  slot={l.Slot,-2} {l.Resource,-8} {l.Priority,-15} {l.Owner,-18} {Math.Max(0f, l.ExpiresAt - now):0.0}s left"));
    }
}
