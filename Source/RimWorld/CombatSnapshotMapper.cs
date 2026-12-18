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

    public static AnimalThreatSnapshot MapAnimal(Pawn animal)
    {
        PackMemberThreatSnapshot threat = MapPackMember(animal);
        var pack = new List<PackMemberThreatSnapshot>();
        Map map = animal.Map;
        foreach (Thing thing in map.listerThings.ThingsOfDef(animal.def))
        {
            if (thing is Pawn member && member != animal && !member.Downed
                && IsHuntableAnimal(member, map)
                && member.Position.DistanceToSquared(animal.Position) <= PackRadius * PackRadius)
            {
                pack.Add(MapPackMember(member));
            }
        }

        return new AnimalThreatSnapshot(animal.thingIDNumber, threat.EffectiveHp, threat.MeleeDps,
            threat.ArmorPenetration, threat.MoveSpeed.GetValueOrDefault(),
            PawnUtility.GetManhunterOnDamageChance(animal.def),
            animal.health.hediffSet.HasHediff(HediffDefOf.Scaria), pack.Count, threat.IsSharpDamage, pack);
    }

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
        [NotNullWhen(true)] out HunterSnapshot? snapshot)
    {
        snapshot = null;
        if (!IsEligibleHunter(hunter, animal) || hunter.equipment?.Primary is not { } weapon
            || !weapon.def.IsWeapon || hunter.equipment.PrimaryEq is not { } equippable)
        {
            return false;
        }

        float distance = hunter.Position.DistanceTo(animal.Position);
        if (!WorkGiver_HunterHunt.HasShieldAndRangedWeapon(hunter)
            && equippable.PrimaryVerb is { } ranged && ranged.verbProps.Ranged && ranged.Available()
            && TryMapRangedAttack(hunter, animal, config, weapon, ranged, distance, out snapshot))
        {
            return true;
        }

        if (!config.AllowSafeSoloMelee && !config.AllowGroupMelee)
            return false;

        MeleeAttack strongest = default;
        foreach (VerbEntry entry in hunter.meleeVerbs.GetUpdatedAvailableVerbsList(false))
        {
            if (!entry.IsMeleeAttack || entry.verb.EquipmentSource != weapon)
                continue;

            MeleeAttack attack = MapMeleeAttack(hunter, entry.verb);
            if (attack.Dps > strongest.Dps)
                strongest = attack;
        }

        if (strongest.Dps <= 0f)
            return false;

        snapshot = CreateHunter(hunter, true, strongest.Dps, 1f, strongest.ArmorPenetration,
            hunter.GetStatValue(StatDefOf.MeleeHitChance), distance);
        return true;
    }

    private static bool IsEligibleHunter(Pawn hunter, Pawn animal)
    {
        if (!hunter.IsFreeColonist || !hunter.Spawned || hunter.Map != animal.Map || hunter.Dead || hunter.Downed
            || hunter.Drafted || hunter.InMentalState || hunter.WorkTagIsDisabled(WorkTags.Violent)
            || hunter.CurJob?.playerForced == true || !HasHuntingWorkEnabled(hunter)
            || animal.IsForbidden(hunter) || !animal.Position.InAllowedArea(hunter)
            || !hunter.CanReserve(animal) || !hunter.CanReach(animal, PathEndMode.Touch, Danger.Deadly))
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

    private static bool HasHuntingWorkEnabled(Pawn hunter)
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
        else if ((verb as Verb_LaunchProjectile)?.Projectile?.projectile is { } projectile
            && projectile.damageDef.harmsHealth)
        {
            damage = projectile.GetDamageAmount(weapon) * shots;
            penetration = projectile.GetArmorPenetration(weapon);
        }
        else
        {
            return false;
        }

        float burstSeconds = (shots - 1) * properties.ticksBetweenBurstShots / (float)GenTicks.TicksPerRealSecond;
        float seconds = properties.warmupTime + properties.AdjustedCooldown(verb, hunter) + burstSeconds;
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
            hunter.GetStatValue(StatDefOf.ArmorRating_Sharp), hunter.GetStatValue(StatDefOf.ArmorRating_Blunt),
            EffectiveHealth(hunter), hunter.GetStatValue(StatDefOf.MoveSpeed),
            distance, PawnUtility.GetManhunterChanceFactorForInstigator(hunter));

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
