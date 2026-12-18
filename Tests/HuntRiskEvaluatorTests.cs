using System;
using OptimalHunting.Domain;

internal static class HuntRiskEvaluatorTests
{
    internal static void Run()
    {
        DocilePreyRequiresAnEffectiveHunter();
        RetaliationUsesEngagementDistanceAndInstigator();
        CombatStrengthAndProtectionChangeSurvival();
        StrongerMixedWeaponsReduceRetaliationRisk();
        InvalidThreatStatsFailClosed();
        FasterRangedHuntersDelayContact();
        PackTailAffectsSurvival();
        PackSnapshotsUseMembersOwnStats();
        MeleeSafetyUsesTheHuntersOwnExposure();
        OvermatchAndUndermatch();
    }

    internal static AnimalThreatSnapshot Prey() => new(
        AnimalId: 1, EffectiveHp: 40f, MeleeDps: 8f, ArmorPenetration: 0f, MoveSpeed: 4f,
        BaseManhunterOnDamageChance: 0.35f, IsScaria: false, NearbySameSpeciesCount: 0);

    internal static HunterSnapshot RangedHunter(int id = 1) => new(
        PawnId: id, IsMelee: false, WeaponDps: 10f, WeaponRange: 1.5f, ArmorPenetration: 0f,
        AccuracyAtEngagementRange: 1f, HuntingStealth: 0f, SharpArmor: 0f, BluntArmor: 0f,
        EffectiveHp: 100f, MoveSpeed: 4f, DistanceToTarget: 10f);

    internal static void Check(bool condition, string contract)
    {
        if (!condition)
        {
            throw new InvalidOperationException(contract);
        }
    }

    private static void DocilePreyRequiresAnEffectiveHunter()
    {
        var config = new HuntingConfig();
        var docile = Prey() with { BaseManhunterOnDamageChance = 0f, NearbySameSpeciesCount = 8 };
        var hunter = RangedHunter();
        var hunt = HuntRiskEvaluator.Evaluate(docile, [hunter], config);
        var empty = HuntRiskEvaluator.Evaluate(docile, [], config);
        var ineffective = HuntRiskEvaluator.Evaluate(docile, [hunter with { WeaponDps = float.NaN }], config);
        Check(hunt.ZeroDownedProbability == 1f && hunt.MaxHunterExpectedDamageRatio == 0f && hunt.MeetsTargetThreshold,
            "Docile prey poses no combat risk when a hunter can kill it");
        Check(empty.ZeroDownedProbability == 0f && ineffective.ZeroDownedProbability == 0f
            && !empty.MeetsTargetThreshold && !ineffective.MeetsTargetThreshold,
            "An empty or ineffective party cannot safely complete a hunt");
    }

    private static void RetaliationUsesEngagementDistanceAndInstigator()
    {
        var animal = Prey() with { BaseManhunterOnDamageChance = 0.8f };
        var hunter = RangedHunter() with { HuntingStealth = 0.25f, InstigatorManhunterFactor = 0.5f };
        float near = HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 3f);
        float middle = HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 16.5f);
        float far = HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 30f);
        Check(MathF.Abs(near - 0.30f) < 1e-6f && MathF.Abs(middle - 0.225f) < 1e-6f
            && MathF.Abs(far - 0.15f) < 1e-6f
            && HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 0f) == near
            && HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 60f) == far,
            "Retaliation interpolates from full to half chance over 3 to 30 tiles");
        Check(HuntRiskEvaluator.ComputePerHitRetaliationChance(animal with { IsScaria = true }, hunter, 30f) == 1f,
            "Scaria guarantees retaliation under the hunting model");
    }

    private static void CombatStrengthAndProtectionChangeSurvival()
    {
        var config = new HuntingConfig();
        var prey = Prey();
        var hunter = RangedHunter();
        float baseline = HuntRiskEvaluator.Evaluate(prey, [hunter], config).ZeroDownedProbability;
        float reinforced = HuntRiskEvaluator.Evaluate(prey, [hunter, RangedHunter(2) with { WeaponDps = 16f }], config)
            .ZeroDownedProbability;
        float larger = HuntRiskEvaluator.Evaluate(prey with { EffectiveHp = 75f, MeleeDps = 12f }, [hunter], config)
            .ZeroDownedProbability;
        float armored = HuntRiskEvaluator.Evaluate(prey, [hunter with { SharpArmor = 1f }], config).ZeroDownedProbability;
        float stealthy = HuntRiskEvaluator.Evaluate(prey, [hunter with { HuntingStealth = 0.75f }], config)
            .ZeroDownedProbability;
        Check(reinforced > baseline && larger < baseline && armored > baseline && stealthy > baseline,
            "Reinforcements, armor, and stealth improve survival while stronger prey increases risk");
    }

    private static void PackTailAffectsSurvival()
    {
        var config = new HuntingConfig();
        var prey = Prey() with { IsScaria = true };
        var hunter = RangedHunter();
        var isolated = HuntRiskEvaluator.Evaluate(prey, [hunter], config);
        var oneNeighbor = HuntRiskEvaluator.Evaluate(prey with { NearbySameSpeciesCount = 1 }, [hunter], config);
        var twoAnimals = HuntRiskEvaluator.Evaluate(prey with { NearbySameSpeciesCount = 1 }, [hunter], config,
            RiskModelTuning.Default with { PackRevengeProbabilityPerNearbyMember = 1f });
        float mixture = (isolated.ZeroDownedProbability + twoAnimals.ZeroDownedProbability) / 2f;
        Check(oneNeighbor.ZeroDownedProbability < isolated.ZeroDownedProbability
            && MathF.Abs(oneNeighbor.ZeroDownedProbability - mixture) < 1e-6f,
            "A nearby animal adds the weighted risk of a second simultaneous engager");
    }

    private static void StrongerMixedWeaponsReduceRetaliationRisk()
    {
        var config = new HuntingConfig();
        var prey = Prey() with { BaseManhunterOnDamageChance = 0.0225f, MeleeDps = 1000f };
        var stronger = RangedHunter(1);
        var weaker = RangedHunter(2) with { WeaponDps = 1f };
        var baseline = HuntRiskEvaluator.Evaluate(prey, [stronger, weaker], config);
        var upgraded = HuntRiskEvaluator.Evaluate(prey, [stronger, weaker with { WeaponDps = 4f }], config);
        Check(upgraded.ExpectedRetaliationProbability < baseline.ExpectedRetaliationProbability
            && upgraded.ZeroDownedProbability > baseline.ZeroDownedProbability,
            "Upgrading the weaker weapon in a mixed party reduces retaliation and improves survival");

        var inaccurate = weaker with { AccuracyAtEngagementRange = 0.5f, HuntingStealth = 1f };
        var mixedAccuracy = HuntRiskEvaluator.Evaluate(prey, [stronger, inaccurate], config);
        double chancePerHit = prey.BaseManhunterOnDamageChance / 1.5d;
        double expectedHits = 40d / (10.5d / 1.5d);
        double expectedRetaliation = 1d - Math.Pow(1d - chancePerHit, expectedHits);
        Check(Math.Abs(mixedAccuracy.ExpectedRetaliationProbability - expectedRetaliation) < 1e-6d,
            "Landed hit rate governs both average damage and retaliation chance when hunters differ in accuracy");
    }

    private static void InvalidThreatStatsFailClosed()
    {
        var config = new HuntingConfig { AllowGroupMelee = true };
        var melee = RangedHunter() with { IsMelee = true };
        var prey = Prey();
        var packMember = new PackMemberThreatSnapshot(40f, 8f, 0f);
        AnimalThreatSnapshot[] invalidThreats =
        [
            prey with { BaseManhunterOnDamageChance = float.NaN },
            prey with { MeleeDps = float.PositiveInfinity },
            prey with { EffectiveHp = 0f },
            prey with { MoveSpeed = float.NegativeInfinity },
            prey with { ArmorPenetration = -1f },
            prey with { NearbyPackMembers = [packMember with { EffectiveHp = float.NaN }] },
            prey with { NearbyPackMembers = [packMember with { MeleeDps = float.PositiveInfinity }] },
            prey with { NearbyPackMembers = [packMember with { ArmorPenetration = -1f }] }
        ];

        foreach (var invalidThreat in invalidThreats)
        {
            var estimate = HuntRiskEvaluator.Evaluate(invalidThreat, [melee], config);
            Check(estimate.ZeroDownedProbability == 0f && estimate.ExpectedRetaliationProbability == 1f
                && estimate.MaxHunterExpectedDamageRatio == 1f && !estimate.MeetsTargetThreshold
                && !HuntRiskEvaluator.IsMeleeHunterSafeForSolo(invalidThreat, melee, config)
                && !HuntRiskEvaluator.IsMeleeHunterSafeForGroup(invalidThreat, melee, [RangedHunter(2)], config),
                "Invalid target or pack stats prevent safe melee authorization");
        }

        var harmlessCharger = prey with { MeleeDps = 0f, IsScaria = true };
        Check(HuntRiskEvaluator.IsMeleeHunterSafeForSolo(harmlessCharger, melee, config),
            "A charging animal with genuinely zero damage remains safe for solo melee");
    }

    private static void FasterRangedHuntersDelayContact()
    {
        var prey = Prey() with { IsScaria = true };
        var config = new HuntingConfig();
        var hunter = RangedHunter() with { WeaponRange = 4f };
        var slow = HuntRiskEvaluator.Evaluate(prey, [hunter with { MoveSpeed = 0.01f }], config);
        var fast = HuntRiskEvaluator.Evaluate(prey, [hunter], config);
        var capped = HuntRiskEvaluator.Evaluate(prey, [hunter with { MoveSpeed = float.MaxValue }], config);
        Check(slow.MaxHunterExpectedDamageRatio > fast.MaxHunterExpectedDamageRatio
            && fast.MaxHunterExpectedDamageRatio > 0f
            && fast.ZeroDownedProbability > slow.ZeroDownedProbability
            && capped == fast,
            "Movement speed delays melee contact for ranged hunters up to the configured kiting cap");
    }

    private static void PackSnapshotsUseMembersOwnStats()
    {
        var config = new HuntingConfig();
        var prey = Prey() with { EffectiveHp = 10f, IsScaria = true, NearbySameSpeciesCount = 1 };
        var hunter = RangedHunter() with { SharpArmor = 1.5f };
        var weakPack = new PackMemberThreatSnapshot(10f, prey.MeleeDps, prey.ArmorPenetration);
        var healthyPack = weakPack with { EffectiveHp = 200f, MeleeDps = 20f };
        var countOnly = HuntRiskEvaluator.Evaluate(prey, [hunter], config);
        var actualWeak = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = [weakPack] }, [hunter], config);
        var actualHealthy = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = [healthyPack] }, [hunter], config);
        var moreHealth = HuntRiskEvaluator.Evaluate(
            prey with { NearbyPackMembers = [weakPack with { EffectiveHp = healthyPack.EffectiveHp }] }, [hunter], config);
        var penetrating = HuntRiskEvaluator.Evaluate(
            prey with { NearbyPackMembers = [healthyPack with { ArmorPenetration = 1.5f }] }, [hunter], config);
        var blunt = HuntRiskEvaluator.Evaluate(
            prey with { NearbyPackMembers = [healthyPack with { IsSharpDamage = false }] }, [hunter], config);
        var noNeighbors = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = [] }, [hunter], config);
        Check(actualWeak == countOnly && actualWeak.ExpectedPackEngagers == actualHealthy.ExpectedPackEngagers
            && moreHealth.ZeroDownedProbability < actualWeak.ZeroDownedProbability
            && actualHealthy.ZeroDownedProbability < moreHealth.ZeroDownedProbability
            && penetrating.ZeroDownedProbability < actualHealthy.ZeroDownedProbability
            && blunt.ZeroDownedProbability < actualHealthy.ZeroDownedProbability
            && noNeighbors.ExpectedPackEngagers == 1f
            && noNeighbors.ZeroDownedProbability > actualWeak.ZeroDownedProbability,
            "Explicit pack members drive pack count, health and damage through the hunter's armor");
    }

    private static void MeleeSafetyUsesTheHuntersOwnExposure()
    {
        var config = new HuntingConfig { AllowGroupMelee = true };
        var predator = Prey() with { IsScaria = true, EffectiveHp = 60f, MeleeDps = 16f };
        var unarmored = RangedHunter() with { IsMelee = true };
        var armored = unarmored with { SharpArmor = 2f, WeaponDps = 32f };
        var vulnerablePartner = RangedHunter(2) with { EffectiveHp = 10f };
        var partyRisk = HuntRiskEvaluator.Evaluate(predator, [armored, vulnerablePartner], config);
        Check(!HuntRiskEvaluator.IsMeleeHunterSafeForSolo(predator, unarmored, config)
            && HuntRiskEvaluator.IsMeleeHunterSafeForSolo(predator, armored, config)
            && !HuntRiskEvaluator.IsMeleeHunterSafeForSolo(predator, armored, config with { AllowSafeSoloMelee = false }),
            "Solo melee requires low predicted damage and an enabled solo melee setting");
        Check(partyRisk.MaxHunterExpectedDamageRatio > config.MaxMeleeExpectedDamageRatio * 1.5f
            && HuntRiskEvaluator.IsMeleeHunterSafeForGroup(predator, armored, [vulnerablePartner], config),
            "Group melee gating uses the melee hunter's own expected damage");
    }

    private static void OvermatchAndUndermatch()
    {
        var config = new HuntingConfig();
        var prey = Prey() with { IsScaria = true };
        var strong = RangedHunter() with { WeaponDps = 30f, SharpArmor = 1.5f };
        var weak = RangedHunter() with { WeaponDps = 2f, EffectiveHp = 40f };
        Check(HuntRiskEvaluator.Evaluate(prey, [strong], config).ZeroDownedProbability > 0.999f
            && HuntRiskEvaluator.Evaluate(prey, [weak], config).ZeroDownedProbability < 0.15f,
            "A severe overmatch approaches certainty while a severe undermatch falls far below the default target");
    }
}
