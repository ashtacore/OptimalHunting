using HarmonyLib;
using OptimalHunting.Domain;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalHunting;

internal static class SoloHuntingPatches
{
    [HarmonyPatch(typeof(CastPositionFinder), nameof(CastPositionFinder.TryFindCastPosition),
        new[] { typeof(CastPositionRequest), typeof(IntVec3) }, new[] { ArgumentType.Normal, ArgumentType.Ref })]
    private static class CastPositionPatch
    {
        [HarmonyPrefix]
        private static bool TryFindCastPositionPrefix(CastPositionRequest newReq, ref IntVec3 dest, ref bool __result)
        {
            if (newReq.caster is not { IsFreeColonist: true, Drafted: false, InMentalState: false } hunter
                || newReq.target is not Pawn { Downed: false } victim
                || hunter.CurJob is not { playerForced: false } job || job.def != JobDefOf.Hunt
                || job.targetA.Pawn != victim || newReq.verb is not { } verb || verb.verbProps.IsMeleeAttack
                || OptimalHuntingMod.Settings is not { } settings
                || newReq.maxRangeFromCaster > 0f || newReq.maxRangeFromLocus > 0f || newReq.maxRegions > 0
                || newReq.preferredCastPosition.HasValue || newReq.validator != null || newReq.wantCoverFromTarget)
            {
                return true;
            }

            if (!TacticalPositionFinder.TryFindTacticalPosition(hunter, victim, verb, settings.ToConfig(),
                friendlyShooterPositions: null, newReq.maxRangeFromTarget, out IntVec3 bestCell))
            {
                return true;
            }

            dest = bestCell;
            __result = true;
            return false;
        }
    }

    [HarmonyPatch(typeof(WorkGiver_HunterHunt), nameof(WorkGiver_HunterHunt.HasHuntingWeapon), typeof(Pawn))]
    private static class HuntingWeaponPatch
    {
        [HarmonyPostfix]
        private static void HasHuntingWeaponPostfix(Pawn p, ref bool __result)
        {
            if (!__result && p.IsFreeColonist
                && OptimalHuntingMod.Settings?.ToConfig() is { } config
                && (config.AllowSafeSoloMelee || config.AllowGroupMelee)
                && CombatSnapshotMapper.HasEligibleMeleeWeapon(p))
            {
                __result = true;
            }
        }
    }

    [HarmonyPatch(typeof(WorkGiver_HunterHunt), nameof(WorkGiver_HunterHunt.HasJobOnThing),
        typeof(Pawn), typeof(Thing), typeof(bool))]
    private static class HuntingJobPatch
    {
        [HarmonyPostfix]
        private static void HasJobOnThingPostfix(Pawn pawn, Thing t, bool __runOriginal, ref bool __result)
        {
            if (!__runOriginal || !__result || !pawn.IsFreeColonist || OptimalHuntingMod.Settings is not { } settings
                || pawn.equipment?.Primary?.def.IsRangedWeapon == true)
            {
                return;
            }

            // Vanilla already checked designation, ideology, reservation and a reachable cast cell.
            // Its hunt driver can approach and cast a melee verb with the normal hunt toils.
            HuntingConfig config = settings.ToConfig();
            __result = config.AllowSafeSoloMelee
                && t is Pawn victim && CombatSnapshotMapper.IsHuntableAnimal(victim, pawn.Map)
                && victim.RaceProps.DeathActionWorker?.DangerousInMelee != true
                && pawn.TryGetAttackVerb(victim, false, false) is { } verb && verb.verbProps.IsMeleeAttack
                && CombatSnapshotMapper.TryMapHunter(pawn, victim, config, out HunterSnapshot? hunter, verb)
                && HuntRiskEvaluator.IsMeleeHunterSafeForSolo(CombatSnapshotMapper.MapAnimal(victim), hunter, config);
        }
    }
}
