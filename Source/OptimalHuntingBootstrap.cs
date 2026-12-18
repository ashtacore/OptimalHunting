using System;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using Verse;

namespace OptimalHunting;

[StaticConstructorOnStartup]
internal static class OptimalHuntingBootstrap
{
    internal static bool HarmonyReady { get; private set; }

    static OptimalHuntingBootstrap()
    {
        try
        {
            ApplyHarmonyPatches();
        }
        catch (Exception exception)
        {
            Log.Error($"[OptimalHunting] Harmony patch initialization failed: {exception}");
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ApplyHarmonyPatches()
    {
        Version? version = typeof(Harmony).Assembly.GetName().Version;
        if (version?.Major != 3)
        {
            Log.Error($"[OptimalHunting] Harmony 3 is required. Found {version?.ToString() ?? "an unknown version"}. Skipping patching.");
            return;
        }

        var harmony = new Harmony("ashtacore.optimalhunting");
        harmony.PatchAll(Assembly.GetExecutingAssembly());
        HarmonyReady = true;

        if (OptimalHuntingMod.Settings?.DebugLogging == true)
        {
            Log.Message("[OptimalHunting] Harmony initialization completed.");
        }
    }
}
