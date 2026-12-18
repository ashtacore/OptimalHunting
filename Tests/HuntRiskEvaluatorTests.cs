using System;
using System.Linq;
using OptimalHunting.Domain;

internal static class HuntRiskEvaluatorTests
{
    internal static void Run()
    {
        DocilePreyRequiresAnEffectiveHunter();
        RetaliationUsesEngagementDistanceAndInstigator();
        MeleeContactTriplesBaseRetaliation();
        RangedDamageUsesTheLiveRetaliationEndpoint();
        RepresentativeMatchupsSizeParties();
        WoundedPreyStillRisksOneFullHit();
        CombatStrengthAndProtectionChangeSurvival();
        StrongerMixedWeaponsReduceRetaliationRisk();
        InvalidThreatStatsFailClosed();
        InvalidHunterRetaliationStatsFailClosed();
        FasterRangedHuntersDelayContact();
        PackTailAffectsSurvival();
        PackSnapshotsUseMembersOwnStats();
        AddingWeakPackMembersDoesNotImproveSurvival();
        FastPackMembersCloseTheRangedStandoff();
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
        float near = HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 1f);
        float middle = HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 15.5f);
        float far = HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 30f);
        Check(MathF.Abs(near - 0.90f) < 1e-6f && MathF.Abs(middle - 0.60f) < 1e-6f
            && MathF.Abs(far - 0.30f) < 1e-6f
            && HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 0f) == near
            && HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 60f) == far,
            "Distance scales retaliation before stealth and the instigator factor");
        var scaria = animal with { BaseManhunterOnDamageChance = 0.1f, IsScaria = true };
        Check(MathF.Abs(HuntRiskEvaluator.ComputePerHitRetaliationChance(scaria, hunter, 30f) - 0.225f) < 1e-6f
            && HuntRiskEvaluator.ComputePerHitRetaliationChance(scaria, RangedHunter(), 1f) == 1f,
            "Scaria adds 50 percentage points before distance, stealth, instigator, and the final clamp");
        foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity, -1f })
        {
            Check(HuntRiskEvaluator.ComputePerHitRetaliationChance(scaria, hunter, invalid) == 1f
                && !HuntRiskEvaluator.Evaluate(scaria, [hunter with { WeaponRange = invalid }], new HuntingConfig())
                    .MeetsTargetThreshold,
                "Invalid engagement ranges fail closed");
        }
    }

    private static void MeleeContactTriplesBaseRetaliation()
    {
        var animal = Prey() with { BaseManhunterOnDamageChance = 0.1f, EffectiveHp = 1f };
        var hunter = RangedHunter();
        Check(MathF.Abs(HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 1f) - 0.30f) < 1e-6f
            && MathF.Abs(HuntRiskEvaluator.ComputePerHitRetaliationChance(animal, hunter, 30f) - 0.10f) < 1e-6f
            && MathF.Abs(HuntRiskEvaluator.Evaluate(animal, [hunter with { IsMelee = true }], new HuntingConfig())
                .ExpectedRetaliationProbability - 0.30f) < 1e-6f,
            "A 10% base retaliation chance is 30% at melee contact and 10% at 30 tiles");
    }

    private static void RepresentativeMatchupsSizeParties()
    {
        // Synthetic adult profiles exercise the default threshold without relying on game assemblies.
        var config = HuntingConfig.Defaults;
        var squad = Enumerable.Range(1, 8).Select(id => RangedHunter(id) with { WeaponRange = 16f }).ToArray();
        var deer = Prey() with { BaseManhunterOnDamageChance = 0f, EffectiveHp = 55f };
        var muffalo = Prey() with { BaseManhunterOnDamageChance = 0.1f, EffectiveHp = 75f };
        var bear = Prey() with { BaseManhunterOnDamageChance = 0.5f, EffectiveHp = 130f, MeleeDps = 14f };
        var elephant = Prey() with { EffectiveHp = 165f, MeleeDps = 12f, NearbySameSpeciesCount = 2 };
        var thrumbo = Prey() with { EffectiveHp = 320f, MeleeDps = 20f, MoveSpeed = 5f };
        var solo = HuntingPartySelector.SelectAutoParty(muffalo, squad, config);
        var pack = HuntingPartySelector.SelectAutoParty(muffalo with { NearbySameSpeciesCount = 3 }, squad, config);
        var docile = HuntingPartySelector.SelectAutoParty(deer, squad, config);
        var grizzly = HuntingPartySelector.SelectAutoParty(bear, squad, config);
        var elephants = HuntingPartySelector.SelectAutoParty(elephant, squad, config);
        var large = HuntingPartySelector.SelectAutoParty(thrumbo, squad, config);
        Check(docile.SelectedHunterIds.Count == 1 && docile.RiskEstimate.ZeroDownedProbability > 0.999f
            && solo.SelectedHunterIds.Count == 1 && solo.MeetsTargetThreshold
            && pack.SelectedHunterIds.Count > 1 && pack.MeetsTargetThreshold
            && grizzly.SelectedHunterIds.Count > 1 && grizzly.MeetsTargetThreshold
            && elephants.SelectedHunterIds.Count >= 3 && elephants.MeetsTargetThreshold
            && large.SelectedHunterIds.Count >= 4 && large.MeetsTargetThreshold,
            "The default 90% target scales parties from docile deer through dangerous packs and thrumbo");

        var cougar = Prey() with { BaseManhunterOnDamageChance = 0.5f, EffectiveHp = 60f, MeleeDps = 16f };
        var unarmored = RangedHunter() with { IsMelee = true, WeaponDps = 32f };
        var armored = unarmored with { SharpArmor = 2f };
        Check(!HuntRiskEvaluator.IsMeleeHunterSafeForSolo(cougar, unarmored, config)
            && HuntRiskEvaluator.IsMeleeHunterSafeForSolo(cougar, armored, config),
            "Against a cougar profile, armor can qualify a melee hunter who would otherwise be rejected");
    }

    private static void RangedDamageUsesTheLiveRetaliationEndpoint()
    {
        var prey = Prey() with { BaseManhunterOnDamageChance = 0.1f, EffectiveHp = 1f };
        var hunter = RangedHunter() with { WeaponRange = 30f, HuntingStealth = 0f, InstigatorManhunterFactor = 1f };
        var estimate = HuntRiskEvaluator.Evaluate(prey, [hunter], new HuntingConfig());
        Check(MathF.Abs(estimate.ExpectedRetaliationProbability - 0.30f) < 1e-6f,
            "One ranged hit at 30 tiles uses the live damage-path retaliation roll of 30% for a 10% base chance");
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

    private static void WoundedPreyStillRisksOneFullHit()
    {
        var prey = Prey() with
        {
            EffectiveHp = 1f,
            BaseManhunterOnDamageChance = 0.5f,
            NearbyPackMembers = [new PackMemberThreatSnapshot(100f, 20f, 0f)]
        };
        var estimate = HuntRiskEvaluator.Evaluate(prey, [RangedHunter() with { WeaponRange = 30f }], new HuntingConfig());
        Check(estimate.ExpectedRetaliationProbability == 1f
            && estimate.ZeroDownedProbability < 0.9f,
            "One landed hit can still trigger a dangerous pack when the target has just one HP");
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
        double chancePerHit = prey.BaseManhunterOnDamageChance * 3d / 1.5d;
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
            prey with { NearbyPackMembers = [packMember with { ArmorPenetration = -1f }] },
            prey with { NearbyPackMembers = [packMember with { MoveSpeed = float.NaN }] },
            prey with { NearbyPackMembers = [packMember with { MoveSpeed = 0f }] }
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

    private static void InvalidHunterRetaliationStatsFailClosed()
    {
        var config = new HuntingConfig { AllowGroupMelee = true };
        var prey = Prey();
        var melee = RangedHunter() with { IsMelee = true, InstigatorManhunterFactor = 0f };
        var partner = RangedHunter(2) with { InstigatorManhunterFactor = 0f };
        foreach (float invalid in new[] { float.NaN, float.PositiveInfinity, -1f })
        {
            HunterSnapshot[] invalidHunters =
            [
                melee with { InstigatorManhunterFactor = invalid },
                melee with { HuntingStealth = invalid }
            ];
            foreach (var hunter in invalidHunters)
            {
                var risk = HuntRiskEvaluator.Evaluate(prey, [hunter], config);
                Check(risk.ZeroDownedProbability == 0f && !risk.MeetsTargetThreshold
                    && HuntRiskEvaluator.ComputePerHitRetaliationChance(prey, hunter, 3f) == 1f
                    && !HuntRiskEvaluator.IsMeleeHunterSafeForSolo(prey, hunter, config)
                    && !HuntRiskEvaluator.IsMeleeHunterSafeForGroup(prey, hunter, [partner], config),
                    "Invalid retaliation inputs prevent melee authorization even when another factor is zero");
            }

            var invalidPrey = prey with { BaseManhunterOnDamageChance = invalid };
            Check(HuntRiskEvaluator.ComputePerHitRetaliationChance(invalidPrey, melee, 3f) == 1f,
                "Malformed base retaliation chance fails closed even with a zero instigator factor");
        }

        var safe = HuntRiskEvaluator.Evaluate(prey, [melee], config);
        Check(safe.ZeroDownedProbability == 1f && safe.ExpectedRetaliationProbability == 0f
            && HuntRiskEvaluator.ComputePerHitRetaliationChance(prey, melee, 3f) == 0f
            && HuntRiskEvaluator.IsMeleeHunterSafeForSolo(prey, melee, config)
            && HuntRiskEvaluator.IsMeleeHunterSafeForGroup(prey, melee, [partner], config),
            "A genuine zero instigator factor still permits safe solo and group melee");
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

    private static void AddingWeakPackMembersDoesNotImproveSurvival()
    {
        var config = new HuntingConfig();
        var prey = Prey() with { EffectiveHp = 10f, MeleeDps = 1f, IsScaria = true };
        var adult = new PackMemberThreatSnapshot(46f, 8f, 0f);
        var juvenile = new PackMemberThreatSnapshot(1f, 1f, 0f);
        HunterSnapshot[] hunters = [RangedHunter()];
        float single = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = [adult] }, hunters, config)
            .ZeroDownedProbability;
        float mixed = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = [adult, juvenile] }, hunters, config)
            .ZeroDownedProbability;
        var allActive = RiskModelTuning.Default with { PackRevengeProbabilityPerNearbyMember = 1f };
        float neither = HuntRiskEvaluator.Evaluate(prey, hunters, config).ZeroDownedProbability;
        float onlyAdult = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = [adult] }, hunters, config, allActive)
            .ZeroDownedProbability;
        float onlyJuvenile = HuntRiskEvaluator.Evaluate(
            prey with { NearbyPackMembers = [juvenile] }, hunters, config, allActive).ZeroDownedProbability;
        float both = HuntRiskEvaluator.Evaluate(
            prey with { NearbyPackMembers = [adult, juvenile] }, hunters, config, allActive).ZeroDownedProbability;
        Check(mixed <= single && mixed < 0.9f
            && MathF.Abs(mixed - (neither + onlyAdult + onlyJuvenile + both) / 4f) < 1e-6f,
            "Adding a weak neighbor does not dilute the risk of an adult pack member");

        float previous = mixed;
        for (int count = 3; count <= 10; count++)
        {
            var pack = new PackMemberThreatSnapshot[count];
            Array.Fill(pack, juvenile);
            pack[0] = adult;
            float survival = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = pack }, hunters, config)
                .ZeroDownedProbability;
            Check(survival <= previous, "Adding a weak neighbor cannot improve survival across the large-pack cutoff");
            previous = survival;
        }
    }

    private static void FastPackMembersCloseTheRangedStandoff()
    {
        var config = new HuntingConfig();
        var prey = Prey() with { EffectiveHp = 10f, MoveSpeed = 0.5f, IsScaria = true };
        var packMember = new PackMemberThreatSnapshot(100f, 20f, 0f, MoveSpeed: 4f);
        HunterSnapshot[] hunters = [RangedHunter() with { WeaponRange = 8f }];
        var isolated = HuntRiskEvaluator.Evaluate(prey, hunters, config);
        var slowPack = HuntRiskEvaluator.Evaluate(
            prey with { NearbyPackMembers = [packMember with { MoveSpeed = null }] }, hunters, config);
        var fastPack = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = [packMember] }, hunters, config);
        var inactivePack = HuntRiskEvaluator.Evaluate(prey with { NearbyPackMembers = [packMember] }, hunters, config,
            RiskModelTuning.Default with { PackRevengeProbabilityPerNearbyMember = 0f });
        Check(isolated == inactivePack && slowPack.ZeroDownedProbability == 1f
            && fastPack.ZeroDownedProbability < slowPack.ZeroDownedProbability
            && fastPack.MaxHunterExpectedDamageRatio > 0f,
            "Only active fast neighbors shorten the standoff and expose ranged hunters to contact damage");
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
