using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using OptimalHunting.Domain;
using RimWorld;
using UnityEngine;
using Verse;

namespace OptimalHunting;

internal static class HuntingGizmoPatches
{
    private static Texture2D? huntIcon;
    internal static Texture2D HuntIcon => huntIcon ??= ContentFinder<Texture2D>.Get("UI/Designators/Hunt");

    [HarmonyPatch]
    private static class PawnGizmos
    {
        private static MethodBase TargetMethod() =>
            RequireTarget(typeof(Pawn), nameof(Pawn.GetGizmos), typeof(IEnumerable<Gizmo>), Type.EmptyTypes);

        private static void Postfix(Pawn __instance, ref IEnumerable<Gizmo> __result, bool __runOriginal)
        {
            if (__runOriginal && GetGizmoComponent(__instance) is { } component)
            {
                __result = ReplaceHuntGizmos(__result, __instance, component);
            }
        }

        private static IEnumerable<Gizmo> ReplaceHuntGizmos(IEnumerable<Gizmo> original, Pawn animal,
            HuntingOrderMapComponent component)
        {
            foreach (Gizmo gizmo in original)
            {
                if (gizmo is not Designator_Hunt)
                    yield return gizmo;
            }

            yield return CreateToggle(animal, component, HuntOrderMode.Solo, "Solo Hunt",
                "Mark this animal for a single hunter through normal hunting work.", 0f, 307101);
            yield return new Command_AutoHuntSplit(animal, component);
            yield return CreateToggle(animal, component, HuntOrderMode.Priority, "Priority Hunt",
                "Mark this animal as a priority hunt and estimate a risk-based party.", 2f, 307102);
        }

        private static Command_Toggle CreateToggle(Pawn animal, HuntingOrderMapComponent component,
            HuntOrderMode mode, string label, string description, float order, int groupKey) => new()
        {
            defaultLabel = label,
            defaultDesc = description,
            icon = HuntIcon,
            Order = order,
            groupKey = groupKey,
            isActive = () => component.TryGetOrder(animal, out HuntOrder? current) && current.Mode == mode,
            toggleAction = () => component.ToggleOrder(animal, mode),
            activateIfAmbiguous = true
        };
    }

    // The selection grid also creates reverse designator commands after calling Pawn.GetGizmos.
    [HarmonyPatch]
    private static class ReverseHuntGizmo
    {
        private static MethodBase TargetMethod() => RequireTarget(typeof(Designator),
            nameof(Designator.CreateReverseDesignationGizmo), typeof(Command_Action), new[] { typeof(Thing) });

        private static void Postfix(Designator __instance, Thing __0, ref Command_Action? __result)
        {
            if (__result != null && __instance is Designator_Hunt && __0 is Pawn animal
                && GetGizmoComponent(animal) != null)
            {
                __result = null;
            }
        }
    }

    [HarmonyPatch]
    private static class AddHuntDesignation
    {
        private static MethodBase TargetMethod() => RequireTarget(typeof(DesignationManager),
            nameof(DesignationManager.AddDesignation), typeof(void), new[] { typeof(Designation) });

        private static void Postfix(DesignationManager __instance, Designation __0, bool __runOriginal)
        {
            if (__runOriginal && __0.def == DesignationDefOf.Hunt && __0.target.Thing is Pawn animal
                && __instance.DesignationOn(animal, DesignationDefOf.Hunt) == __0)
            {
                __instance.map.GetComponent<HuntingOrderMapComponent>()?.OnExternalHuntDesignated(animal);
            }
        }
    }

    [HarmonyPatch]
    private static class RemoveHuntDesignation
    {
        private static MethodBase TargetMethod() => RequireTarget(typeof(DesignationManager),
            nameof(DesignationManager.RemoveDesignation), typeof(void), new[] { typeof(Designation) });

        private static void Postfix(DesignationManager __instance, Designation __0, bool __runOriginal)
        {
            if (__runOriginal && __0.def == DesignationDefOf.Hunt && __0.target.Thing is Pawn animal
                && __instance.DesignationOn(animal, DesignationDefOf.Hunt) == null)
            {
                __instance.map.GetComponent<HuntingOrderMapComponent>()?.OnExternalHuntRemoved(animal);
            }
        }
    }

    private static MethodInfo RequireTarget(Type type, string name, Type returnType, Type[] parameters)
    {
        MethodInfo? method = AccessTools.Method(type, name, parameters);
        return method?.ReturnType == returnType ? method : throw new MissingMethodException(type.FullName, name);
    }

    private static HuntingOrderMapComponent? GetGizmoComponent(Pawn animal) =>
        animal.Map is { } map && map == Find.CurrentMap
            && (map.IsPlayerHome || map.ParentFaction == Faction.OfPlayer)
            && CombatSnapshotMapper.IsHuntableAnimal(animal, map)
            ? map.GetComponent<HuntingOrderMapComponent>()
            : null;
}
