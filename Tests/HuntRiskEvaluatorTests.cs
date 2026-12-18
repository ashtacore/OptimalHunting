using System;
using OptimalHunting.Domain;

internal static class HuntRiskEvaluatorTests
{
    internal static void Run()
    {
        DocilePreyRequiresAnEffectiveHunter();
        RetaliationUsesEngagementDistanceAndInstigator();
        CombatStrengthAndProtectionChangeSurvival();
        PackTailAffectsSurvival();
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
