using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalHunting;

internal static class CalibrationPatches
{
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.ExitMap), typeof(bool), typeof(Rot4))]
    private static class ExitMapPatch
    {
        private static void Prefix(Pawn __instance, out CalibrationMapComponent? __state)
        {
            __state = null;
            if (!Prefs.DevMode || __instance.Map is not { } map
                || map.GetComponent<CalibrationMapComponent>() is not { } tracker
                || !tracker.IsTracking(__instance) || !__instance.Position.CloseToEdge(map, 1))
                return;

            __state = tracker;
        }

        private static void Postfix(Pawn __instance, CalibrationMapComponent? __state, bool __runOriginal)
        {
            if (__runOriginal)
                __state?.NotifyExitedMap(__instance);
        }
    }

    [HarmonyPatch(typeof(Pawn_MindState), "StartManhunterBecauseOfPawnAction",
        typeof(Pawn), typeof(string), typeof(bool))]
    private static class RevengePatch
    {
        private static void Prefix(Pawn_MindState __instance, out List<Pawn>? __state)
        {
            // Snapshot before vanilla rolls for pack revenge so existing manhunters are excluded.
            __state = Prefs.DevMode
                ? __instance.pawn.Map?.GetComponent<CalibrationMapComponent>()?.FindRevengeCandidates(__instance.pawn)
                : null;
        }

        private static void Postfix(Pawn_MindState __instance, List<Pawn>? __state, bool __runOriginal)
        {
            if (__runOriginal && __state != null)
                __instance.pawn.Map?.GetComponent<CalibrationMapComponent>()?.RecordRevengeParticipants(__state);
        }
    }

    [HarmonyPatch(typeof(DesignationManager), nameof(DesignationManager.AllDesignations), MethodType.Getter)]
    private static class SaveDesignationsPatch
    {
        private static void Postfix(DesignationManager __instance, ref List<Designation> __result)
        {
            if (Scribe.mode != LoadSaveMode.Saving
                || __instance.map.GetComponent<HuntingOrderMapComponent>() is not { HasCalibrationOwnedOrders: true } orders)
                return;

            // The manager copies this list into its save snapshot. Keep the live designation list intact.
            List<Designation>? persistent = null;
            for (int i = 0; i < __result.Count; i++)
            {
                Designation designation = __result[i];
                if (designation.def == DesignationDefOf.Hunt && designation.target.Thing is Pawn animal
                    && orders.OwnsCalibrationOrder(animal))
                {
                    persistent ??= __result.GetRange(0, i);
                }
                else
                {
                    persistent?.Add(designation);
                }
            }

            if (persistent != null)
                __result = persistent;
        }
    }
}
