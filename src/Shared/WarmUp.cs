// SPDX-License-Identifier: MIT
// Shared by HumanBots and HumanNades: compiles the plugin in the background while the map loads.
using System;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;

namespace BotCost;

// .NET compiles a method on its first call. Without this the first round start froze the server for about 300 ms
// and the first fight of a match for 50 to 70 ms.
public static class WarmUp
{
    private static string? _result;

    public static string? TakeResult() => Interlocked.Exchange(ref _result, null);

    public static (int Done, int Failed) Compile(Assembly assembly)
    {
        const BindingFlags All = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        int done = 0, failed = 0;
        Type?[] types;
        try { types = assembly.GetTypes(); }
        catch (ReflectionTypeLoadException ex) { types = ex.Types; }
        foreach (var type in types)
        {
            if (type is null || type.ContainsGenericParameters) continue;
            MethodBase[] methods = [.. type.GetMethods(All), .. type.GetConstructors(All)];
            foreach (var method in methods)
            {
                if (method.IsAbstract || method.ContainsGenericParameters || method.GetMethodBody() is null) continue;
                try { RuntimeHelpers.PrepareMethod(method.MethodHandle); done++; }
                catch (Exception) { failed++; } // it then compiles on its first call, as before
            }
        }
        return (done, failed);
    }

    // extra: library code that only the plugin can name, such as its JSON types. It must not touch the game or live plugin state.
    // The result waits for TakeResult, because the console belongs to the game thread.
    public static void Start(Assembly assembly, Action? extra = null)
    {
        new Thread(() =>
        {
            try
            {
                var watch = Stopwatch.StartNew();
                var (done, failed) = Compile(assembly);
                extra?.Invoke();
                _result = $"warm-up: methods={done} failed={failed} ms={watch.ElapsedMilliseconds}";
            }
            catch (Exception ex) { _result = $"WARNING warm-up stopped: {ex.Message}"; }
        }) { IsBackground = true, Priority = ThreadPriority.BelowNormal, Name = "bot warm-up" }.Start();
    }
}
