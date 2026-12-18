using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using OptimalHunting.Domain;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalHunting;

internal static class CombatSnapshotMapper
{
    private const int PackRadius = 24;
    // HealthScale is a multiplier relative to an adult human.
    private const float ReferenceHealth = 100f;

    public static bool IsHuntableAnimal(Pawn animal, Map map) =>
        animal.Spawned && animal.Map == map && !animal.Dead && animal.IsAnimal
        && animal.Faction != Faction.OfPlayer && animal.Faction?.def.humanlikeFaction != true
        && !PawnUtility.IsPrisonerInPrisonCell(animal);

    public static AnimalThreatSnapshot MapAnimal(Pawn animal, List<GridPoint>? packPositions = null)
    {
        PackMemberThreatSnapshot threat = MapPackMember(animal);
        var pack = new List<PackMemberThreatSnapshot>();
        Map map = animal.Map;
        foreach (Thing thing in map.listerThings.ThingsOfDef(animal.def))
        {
            if (thing is Pawn member && IsNearbyPackMember(member, animal, map))
            {
                pack.Add(MapPackMember(member));
                packPositions?.Add(new GridPoint(member.Position.x, member.Position.z));
            }
        }

        return new AnimalThreatSnapshot(animal.thingIDNumber, threat.EffectiveHp, threat.MeleeDps,
            threat.ArmorPenetration, threat.MoveSpeed.GetValueOrDefault(),
            PawnUtility.GetManhunterOnDamageChance(animal.def),
            animal.health.hediffSet.HasHediff(HediffDefOf.Scaria), pack.Count, threat.IsSharpDamage, pack);
    }

    internal static bool IsNearbyPackMember(Pawn member, Pawn animal, Map map) =>
        member != animal && !member.Downed && IsHuntableAnimal(member, map)
        && member.Position.DistanceToSquared(animal.Position) <= PackRadius * PackRadius;

    public static PackMemberThreatSnapshot MapPackMember(Pawn animal)
    {
        MeleeAttack strongest = default;
        foreach (VerbEntry entry in animal.meleeVerbs.GetUpdatedAvailableVerbsList(false))
        {
            if (!entry.IsMeleeAttack)
                continue;

            MeleeAttack attack = MapMeleeAttack(animal, entry.verb);
            if (attack.Dps > strongest.Dps)
                strongest = attack;
        }

        return new PackMemberThreatSnapshot(EffectiveHealth(animal), strongest.Dps,
            strongest.ArmorPenetration, strongest.IsSharp, animal.GetStatValue(StatDefOf.MoveSpeed));
    }

    public static bool TryMapHunter(Pawn hunter, Pawn animal, HuntingConfig config,
        [NotNullWhen(true)] out HunterSnapshot? snapshot, Verb? selectedMeleeVerb = null,
        bool requireTargetReservation = true, bool forPriorityCallup = false)
    {
        snapshot = null;
        if (!IsEligibleHunter(hunter, animal, requireTargetReservation)
            || (forPriorityCallup && IsBusyWithEmergencyOrProtectedJob(hunter))
            || hunter.equipment?.Primary is not { } weapon
            || !weapon.def.IsWeapon || hunter.equipment.PrimaryEq is not { } equippable)
        {
            return false;
        }

        float distance = hunter.Position.DistanceTo(animal.Position);
        if (weapon.def.IsRangedWeapon)
        {
            return equippable.PrimaryVerb is { } ranged && ranged.verbProps.Ranged && ranged.Available()
                && !ranged.verbProps.onlyManualCast && ranged.GetDamageDef()?.harmsHealth == true
                && !VerbUtility.UsesExplosiveProjectiles(ranged)
                && !WorkGiver_HunterHunt.HasShieldAndRangedWeapon(hunter)
                && TryMapRangedAttack(hunter, animal, config, weapon, ranged, distance, out snapshot);
        }

        if ((!config.AllowSafeSoloMelee && !config.AllowGroupMelee)
            || !TryGetMeleeAttack(hunter, out MeleeAttack strongest, selectedMeleeVerb))
            return false;

        snapshot = CreateHunter(hunter, true, strongest.Dps, 1f, strongest.ArmorPenetration,
            hunter.GetStatValue(StatDefOf.MeleeHitChance), distance);
        return true;
    }

    internal static bool HasEligibleMeleeWeapon(Pawn hunter) => TryGetMeleeAttack(hunter, out _);

    private static bool TryGetMeleeAttack(Pawn hunter, out MeleeAttack strongest, Verb? selectedVerb = null)
    {
        strongest = default;
        if (hunter.equipment?.Primary is not { } weapon || !weapon.def.IsWeapon || weapon.def.IsRangedWeapon
            || hunter.meleeVerbs == null || !hunter.kindDef.canMeleeAttack
            || hunter.WorkTagIsDisabled(WorkTags.Violent))
        {
            return false;
        }

        foreach (VerbEntry entry in hunter.meleeVerbs.GetUpdatedAvailableVerbsList(false))
        {
            if (!entry.IsMeleeAttack || entry.verb.EquipmentSource != weapon
                || (selectedVerb != null && entry.verb != selectedVerb))
                continue;

            MeleeAttack attack = MapMeleeAttack(hunter, entry.verb);
            if (attack.Dps > strongest.Dps)
                strongest = attack;
        }

        return strongest.Dps > 0f;
    }

    internal static bool IsBusyWithEmergencyOrProtectedJob(Pawn pawn)
    {
        Job? job = pawn.CurJob;
        if (job == null)
            return false;

        JobDef def = job.def;
        return job.playerForced || job.workGiverDef?.emergency == true
            || def == JobDefOf.BeatFire || def == JobDefOf.ExtinguishSelf || def == JobDefOf.Rescue
            || def == JobDefOf.TakeToBedToOperate || def == JobDefOf.Flee || def == JobDefOf.FleeAndCower
            || (def == JobDefOf.TendPatient && job.targetA.Pawn is { } patient
                && HealthAIUtility.ShouldBeTendedNowByPlayerUrgent(patient));
    }

    internal static bool IsEligibleHunter(Pawn hunter, Pawn animal, bool requireTargetReservation)
    {
        if (!hunter.IsFreeColonist || !hunter.Spawned || hunter.Map != animal.Map || hunter.Dead || hunter.Downed
            || hunter.Drafted || hunter.InMentalState || hunter.WorkTagIsDisabled(WorkTags.Violent)
            || hunter.CurJob?.playerForced == true || !HasHuntingWorkEnabled(hunter)
            || animal.IsForbidden(hunter) || !animal.Position.InAllowedArea(hunter)
            || (requireTargetReservation && !hunter.CanReserve(animal))
            || !hunter.CanReach(animal, PathEndMode.Touch, Danger.Deadly))
        {
            return false;
        }

        if (!ModsConfig.IdeologyActive)
            return true;

        if (HistoryEventUtility.IsKillingInnocentAnimal(hunter, animal)
            && !IdeoUtility.DoerWillingToDo(HistoryEventDefOf.KilledInnocentAnimal, hunter))
        {
            return false;
        }

        return hunter.Ideo?.IsVeneratedAnimal(animal) != true
            || IdeoUtility.DoerWillingToDo(HistoryEventDefOf.HuntedVeneratedAnimal, hunter);
    }

    internal static bool HasHuntingWorkEnabled(Pawn hunter)
    {
        if (hunter.workSettings is not { } settings)
            return false;

        foreach (WorkGiverDef giver in DefDatabase<WorkGiverDef>.AllDefsListForReading)
        {
            if (typeof(WorkGiver_HunterHunt).IsAssignableFrom(giver.giverClass)
                && giver.workType is { } workType && !hunter.WorkTypeIsDisabled(workType)
                && settings.WorkIsActive(workType) && giver.Worker.MissingRequiredCapacity(hunter) == null)
            {
                return true;
            }
        }

        return false;
    }

    private static bool TryMapRangedAttack(Pawn hunter, Pawn animal, HuntingConfig config, Thing weapon,
        Verb verb, float distance, [NotNullWhen(true)] out HunterSnapshot? snapshot)
    {
        snapshot = null;
        VerbProperties properties = verb.verbProps;
        float range = verb.EffectiveRange;
        if (range <= 0f || !properties.violent)
            return false;

        float damage;
        float penetration;
        int shots = Math.Max(1, properties.burstShotCount);
        if (verb is Verb_ShootBeam && properties.beamTotalDamage > 0f)
        {
            damage = properties.beamTotalDamage;
            penetration = properties.beamDamageDef?.defaultArmorPenetration ?? 0f;
        }
        else if ((verb as Verb_LaunchProjectile)?.Projectile?.projectile is { } projectile)
        {
            damage = projectile.GetDamageAmount(weapon) * shots;
            penetration = projectile.GetArmorPenetration(weapon);
        }
        else
        {
            return false;
        }

        float burstSeconds = (shots - 1) * properties.ticksBetweenBurstShots / (float)GenTicks.TicksPerRealSecond;
        float warmup = verb.WarmupTime * hunter.GetStatValue(StatDefOf.AimingDelayFactor);
        float seconds = warmup + properties.AdjustedCooldown(verb, hunter) + burstSeconds;
        if (damage <= 0f || seconds <= 0f)
            return false;

        float engagementRange = PawnUtility.GetManhunterOnDamageChance(animal.def) > 0f
            || animal.health.hediffSet.HasHediff(HediffDefOf.Scaria)
            ? range
            : Math.Clamp(config.CloseInDocileRange, Math.Min(range, Math.Max(1f, properties.minRange)), range);
        float accuracy = ShotReport.HitFactorFromShooter(hunter, engagementRange,
            hunter.GetStatValue(StatDefOf.ShootingAccuracyPawn)) * properties.GetHitChanceFactor(weapon, engagementRange);
        snapshot = CreateHunter(hunter, false, damage / seconds, engagementRange, penetration, accuracy, distance);
        return true;
    }

    private static HunterSnapshot CreateHunter(Pawn hunter, bool isMelee, float dps, float range,
        float penetration, float accuracy, float distance) =>
        new(hunter.thingIDNumber, isMelee, dps, range, penetration, accuracy,
            hunter.GetStatValue(StatDefOf.HuntingStealth),
            GetOverallArmor(hunter, StatDefOf.ArmorRating_Sharp), GetOverallArmor(hunter, StatDefOf.ArmorRating_Blunt),
            EffectiveHealth(hunter), hunter.GetStatValue(StatDefOf.MoveSpeed),
            distance, PawnUtility.GetManhunterChanceFactorForInstigator(hunter));

    private static float GetOverallArmor(Pawn pawn, StatDef armorStat)
    {
        float innateProtection = Math.Clamp(pawn.GetStatValue(armorStat) / 2f, 0f, 1f);
        float overallProtection = innateProtection;
        if (pawn.apparel?.WornApparel is { Count: > 0 } apparel)
        {
            var layers = new float[apparel.Count];
            for (int i = 0; i < apparel.Count; i++)
                layers[i] = 1f - Math.Clamp(apparel[i].GetStatValue(armorStat) / 2f, 0f, 1f);

            HediffSet hediffs = pawn.health.hediffSet;
            foreach (BodyPartRecord part in hediffs.GetNotMissingParts(depth: BodyPartDepth.Outside))
            {
                if (part.coverageAbs <= 0f || hediffs.PartOrAnyAncestorHasDirectlyAddedParts(part))
                    continue;

                float unprotected = 1f - innateProtection;
                for (int i = 0; i < apparel.Count; i++)
                {
                    if (apparel[i].def.apparel.CoversBodyPart(part))
                        unprotected *= layers[i];
                }

                // Each layer reduces the protection left to gain. Uncovered parts retain innate armor.
                overallProtection += part.coverageAbs * (1f - unprotected - innateProtection);
            }
        }

        return Math.Clamp(overallProtection * 2f, 0f, 2f);
    }

    private static MeleeAttack MapMeleeAttack(Pawn pawn, Verb verb)
    {
        VerbProperties properties = verb.verbProps;
        float cooldown = properties.AdjustedCooldown(verb, pawn);
        if (cooldown <= 0f)
            return default;

        // The adjusted values include the live verb's Tool, equipment and pawn factors.
        return new MeleeAttack(properties.AdjustedMeleeDamageAmount(verb, pawn) / cooldown,
            properties.AdjustedArmorPenetration(verb, pawn),
            properties.meleeDamageDef?.armorCategory == DamageArmorCategoryDefOf.Sharp);
    }

    private static float EffectiveHealth(Pawn pawn) =>
        pawn.HealthScale * ReferenceHealth * pawn.health.summaryHealth.SummaryHealthPercent;

    private readonly record struct MeleeAttack(float Dps, float ArmorPenetration, bool IsSharp);
}
