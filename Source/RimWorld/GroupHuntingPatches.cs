using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalHunting;

internal static class GroupHuntingPatches
{
    [HarmonyPatch(typeof(WorkGiver_HunterHunt), nameof(WorkGiver_HunterHunt.HasJobOnThing),
        typeof(Pawn), typeof(Thing), typeof(bool))]
    private static class HasJobPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn pawn, Thing t, bool forced, ref bool __result)
        {
            if (t is not Pawn victim || pawn.Map?.GetComponent<HuntingOrderMapComponent>() is not { } component
                || !component.TryGetManagedHunt(victim, out int? soloHunterId))
                return true;

            if (soloHunterId == pawn.thingIDNumber)
                return true;

            __result = !soloHunterId.HasValue && component.TryCanPawnJoinGroupHunt(pawn, victim, forced);
            return false;
        }
    }

    [HarmonyPatch(typeof(WorkGiver_HunterHunt), nameof(WorkGiver_HunterHunt.JobOnThing),
        typeof(Pawn), typeof(Thing), typeof(bool))]
    private static class MakeJobPatch
    {
        [HarmonyPrefix]
        private static bool Prefix(Pawn pawn, Thing t, bool forced, ref Job? __result)
        {
            if (t is not Pawn victim || pawn.Map?.GetComponent<HuntingOrderMapComponent>() is not { } component
                || !component.TryGetManagedHunt(victim, out int? soloHunterId))
                return true;

            if (soloHunterId == pawn.thingIDNumber)
                return true;

            __result = !soloHunterId.HasValue && component.TryCanPawnJoinGroupHunt(pawn, victim, forced)
                ? HuntingOrderMapComponent.MakeGroupJob(victim)
                : null;
            return false;
        }
    }

    [HarmonyPatch(typeof(Pawn_MindState), "StartManhunterBecauseOfPawnAction",
        typeof(Pawn), typeof(string), typeof(bool))]
    private static class StartManhunterPatch
    {
        [HarmonyPostfix]
        private static void Postfix(Pawn_MindState __instance, bool __runOriginal)
        {
            Pawn animal = __instance.pawn;
            if (__runOriginal && HuntingOrderMapComponent.IsTargetAggroed(animal))
                animal.Map?.GetComponent<HuntingOrderMapComponent>()?.NotifyAnimalAggroed(animal);
        }
    }
}
