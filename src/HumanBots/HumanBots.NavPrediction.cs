using CounterStrikeSharp.API;
using System.Numerics;

namespace HumanBots;

public sealed partial class HumanBotsPlugin
{
    private Task<NavGraph?>? _loadingNav;
    private string? _navMap;
    private NavGraph? _predictionNav;

    private void PreparePrediction()
    {
        string map = Server.MapName;
        if (_navMap == map) return;
        _navMap = map;
        _predictionNav = null;
        _loadingNav = null;
        if (string.IsNullOrEmpty(map) || map != Path.GetFileName(map)) return;
        var folder = new DirectoryInfo(ModuleDirectory);
        while (folder != null && !folder.Name.Equals("addons", StringComparison.OrdinalIgnoreCase)) folder = folder.Parent;
        if (folder?.Parent == null) return;
        string path = Path.Combine(folder.Parent.FullName, "maps", map + ".vpk");
        _loadingNav = Task.Run<NavGraph?>(() =>
        {
            try { return NavReader.Read(path); }
            catch (Exception) { return null; } // no raw paths in server logs
        });
    }

    private void AcceptPrediction()
    {
        if (_loadingNav is not { IsCompletedSuccessfully: true } ready) return;
        _loadingNav = null;
        _predictionNav = ready.Result;
        Log($"navigation prediction: static areas={_predictionNav?.Count ?? 0}");
    }

    private readonly Dictionary<(int Enemy, int X, int Y, int Z), NavGraph.Field?> _fields = new();
    private int _emerges, _fieldTick;

    // Ways from the place somebody believes the enemy was at. One belief of a team is measured once, not once per bot and thought.
    private NavGraph.Field? FieldFrom(int enemy, Vector3 at)
    {
        if (_predictionNav == null) return null;
        var key = (enemy, (int)MathF.Round(at.X / 24f), (int)MathF.Round(at.Y / 24f), (int)MathF.Round(at.Z / 24f));
        if (_fields.TryGetValue(key, out var known)) return known;
        // Half a millisecond on a real map: never two of them in one tick. The next thought asks again.
        if (_fieldTick == Server.TickCount) return null;
        _fieldTick = Server.TickCount;
        if (_fields.Count >= 48) _fields.Clear();
        return _fields[key] = _predictionNav.Walk(at, 1300f, 400);
    }

    // Where he can come out by now. Only from what this bot knows: the last place, how long ago, and how he ran if he saw that himself.
    private Vector3? NextExit(NavGraph.Field field, Vector3 own, Vector3 velocity, float age, int elo, Func<KnownAngle, bool> clear)
    {
        if (_predictionNav is not { } nav || age <= 0f || age > 2f * NavGraph.Horizon(elo)) return null;
        var exit = nav.Emerge(field, own, velocity, age, p => clear(new KnownAngle(p, 1f, PortalId(p))));
        if (exit != null) _emerges++;
        return exit;
    }

    // Lines to such places are remembered like those to learned angles.
    private static int PortalId(Vector3 p) => 4_000_000 + (HashCode.Combine((int)p.X, (int)p.Y, (int)p.Z) & 0xFFFFFF);

    private Vector3? PredictedExit(int slot, Observation observation, float now, int elo)
    {
        if (_predictionNav?.Predict(observation, now, elo) is not { } portal) return null;
        // A closed door or lift can invalidate a static route. Never give precision
        // to an unverified prediction. Reject bends if we cannot establish the corridor.
        Vector3 height = Vector3.UnitZ * 48;
        if (Utilities.GetPlayerFromSlot(slot)?.PlayerPawn.Value is not { IsValid: true } pawn ||
            CheckLine(pawn, observation.Point + height, portal + height) != LineStatus.Clear ||
            CheckObjectiveLine(slot, portal + Vector3.UnitZ * EyeHeight) != LineStatus.Clear) return null;
        return portal;
    }
}
