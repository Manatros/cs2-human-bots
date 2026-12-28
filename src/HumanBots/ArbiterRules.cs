namespace HumanBots;

public enum BotResource { View, Movement, Fire, Weapon, Jump, Crouch, Throw }

public enum ArbPriority { Tactics = 10, Combat = 20, EmergencyReflex = 30, Objective = 40 }

public sealed record ResourceLease(int Slot, BotResource Resource, ArbPriority Priority, string Owner, float ExpiresAt, Action? OnLost);

// One owner per bot and resource. A request wins against equal or lower priority; the loser's OnLost
// callback undoes its engine-side override before the new owner starts its own.
// Multi-resource sequences (e.g. grenade throws or plant/defuse) use TryAcquireSet so partial preemption cannot occur.
public sealed class ResourceArbiter
{
    private readonly Dictionary<(int Slot, BotResource Resource), ResourceLease> _leases = new();

    public int Preemptions { get; private set; }
    public int Denials { get; private set; }
    public int Expirations { get; private set; }
    public Action<string>? Trace { get; set; }

    public bool HasOwner(int slot, BotResource resource, string owner, float now) =>
        _leases.TryGetValue((slot, resource), out var lease) && lease.Owner == owner && now < lease.ExpiresAt;

    public string? OwnerOf(int slot, BotResource resource, float now) =>
        _leases.TryGetValue((slot, resource), out var lease) && now < lease.ExpiresAt ? lease.Owner : null;

    public bool CanAcquire(int slot, BotResource resource, ArbPriority priority, float now, bool countDenial = true)
    {
        if (!_leases.TryGetValue((slot, resource), out var held) || now >= held.ExpiresAt || priority >= held.Priority) return true;
        if (countDenial)
        {
            Denials++;
            Trace?.Invoke($"arbiter deny slot={slot} res={resource} req={priority} held={held.Owner}/{held.Priority}");
        }
        return false;
    }

    public bool TryAcquire(int slot, BotResource resource, ArbPriority priority, string owner, float ttl, float now, Action? onLost = null)
    {
        if (!CanAcquire(slot, resource, priority, now)) return false;
        var key = (slot, resource);
        if (_leases.Remove(key, out var old) && old.Owner != owner)
        {
            if (now < old.ExpiresAt)
            {
                Preemptions++;
                Trace?.Invoke($"arbiter preempt slot={slot} res={resource} old={old.Owner}/{old.Priority} new={owner}/{priority}");
            }
            else Expirations++;
            old.OnLost?.Invoke();
        }
        _leases[key] = new ResourceLease(slot, resource, priority, owner, now + Math.Max(0.01f, ttl), onLost);
        return true;
    }

    // Atomically checks all resources before preempting any of them. OnLost fires at most once if any member is lost.
    public bool TryAcquireSet(int slot, ReadOnlySpan<BotResource> resources, ArbPriority priority, string owner, float ttl, float now, Action? onLost = null)
    {
        if (resources.Length == 0) return true;
        foreach (var resource in resources)
        {
            if (!CanAcquire(slot, resource, priority, now, countDenial: false))
            {
                Denials++;
                Trace?.Invoke($"arbiter deny_set slot={slot} owner={owner}/{priority} blocked={resource}");
                return false;
            }
        }
        bool fired = false;
        Action? wrapped = onLost == null ? null : () =>
        {
            if (fired) return;
            fired = true;
            onLost();
        };
        foreach (var resource in resources)
            TryAcquire(slot, resource, priority, owner, ttl, now, wrapped);
        Trace?.Invoke($"arbiter acquire_set slot={slot} owner={owner}/{priority} count={resources.Length} ttl={ttl:0.00}");
        return true;
    }

    // Only the owner can give a lease back, so a late timer never frees somebody else's lock.
    public void Release(int slot, BotResource resource, string owner)
    {
        var key = (slot, resource);
        if (_leases.TryGetValue(key, out var held) && held.Owner == owner) _leases.Remove(key);
    }

    public void ReleaseSet(int slot, ReadOnlySpan<BotResource> resources, string owner)
    {
        foreach (var resource in resources) Release(slot, resource, owner);
    }

    public void ReleaseSlot(int slot, bool invokeOnLost = false)
    {
        List<Action>? callbacks = null;
        foreach (var resource in Enum.GetValues<BotResource>())
        {
            if (_leases.Remove((slot, resource), out var held) && invokeOnLost && held.OnLost != null)
                (callbacks ??= []).Add(held.OnLost);
        }
        if (callbacks == null) return;
        foreach (var cb in callbacks) cb();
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
            Trace?.Invoke($"arbiter expire slot={lease.Slot} res={lease.Resource} owner={lease.Owner}");
            lease.OnLost?.Invoke();
        }
    }

    public void Clear() => _leases.Clear();

    public IReadOnlyList<ResourceLease> Snapshot() => _leases.Values.OrderBy(l => l.Slot).ThenBy(l => l.Resource).ToList();
}
