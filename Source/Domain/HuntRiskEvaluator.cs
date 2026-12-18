using System;
using System.Collections.Generic;

namespace OptimalHunting.Domain;

public static class HuntRiskEvaluator
{
    private const float MeleeContactRange = 1.5f;

    public static float ComputePerHitRetaliationChance(
        AnimalThreatSnapshot animal, HunterSnapshot hunter, float engagementDistance)
    {
        if (animal.IsScaria)
        {
            return 1f;
        }

        double distanceFactor = 1d - 0.5d * Math.Clamp((NonNegative(engagementDistance) - 3d) / 27d, 0d, 1d);
        double chance = NonNegative(animal.BaseManhunterOnDamageChance) * distanceFactor
            * (1d - UnitInterval(hunter.HuntingStealth)) * NonNegative(hunter.InstigatorManhunterFactor);
        return (float)Math.Min(chance, 1d);
    }

    public static float ComputeArmorDamageMultiplier(float armorRating, float armorPenetration, RiskModelTuning tuning) =>
        (float)ArmorDamageMultiplier(armorRating, armorPenetration, tuning.Normalized().MinimumArmorDamageMultiplier);

    public static HuntRiskEstimate Evaluate(
        AnimalThreatSnapshot animal, IReadOnlyList<HunterSnapshot> hunters, HuntingConfig config,
        RiskModelTuning? tuning = null) =>
        EvaluateParty(animal, hunters, config.Normalized(), (tuning ?? RiskModelTuning.Default).Normalized());

    public static bool IsMeleeHunterSafeForSolo(
        AnimalThreatSnapshot animal, HunterSnapshot hunter, HuntingConfig config, RiskModelTuning? tuning = null)
    {
        if (!hunter.IsMelee || !config.AllowSafeSoloMelee || !CanContribute(hunter))
        {
            return false;
        }

        config = config.Normalized();
        HuntRiskEstimate estimate = EvaluateParty(animal, new[] { hunter }, config,
            (tuning ?? RiskModelTuning.Default).Normalized());
        return IsSoloMeleeEligible(hunter, config, estimate);
    }

    public static bool IsMeleeHunterSafeForGroup(
        AnimalThreatSnapshot animal, HunterSnapshot hunter, IReadOnlyList<HunterSnapshot> currentParty,
        HuntingConfig config, RiskModelTuning? tuning = null)
    {
        if (!hunter.IsMelee || !config.AllowGroupMelee || !CanContribute(hunter))
        {
            return false;
        }

        config = config.Normalized();
        var party = new List<HunterSnapshot>(currentParty.Count + 1);
        foreach (HunterSnapshot member in currentParty)
        {
            if (member.PawnId != hunter.PawnId)
            {
                party.Add(member);
            }
        }

        party.Add(hunter);
        Span<double> damageRatios = party.Count <= 32 ? stackalloc double[party.Count] : new double[party.Count];
        HuntRiskEstimate estimate = EvaluateParty(animal, party, config,
            (tuning ?? RiskModelTuning.Default).Normalized(), damageRatios);
        return IsGroupMeleeEligible(config, estimate, damageRatios[^1]);
    }

    internal static bool IsSoloMeleeEligible(HunterSnapshot hunter, HuntingConfig config, HuntRiskEstimate estimate) =>
        hunter.IsMelee && config.AllowSafeSoloMelee && estimate.MeetsTargetThreshold
        && (estimate.ExpectedRetaliationProbability == 0f
            || estimate.MaxHunterExpectedDamageRatio <= config.MaxMeleeExpectedDamageRatio);

    internal static bool IsGroupMeleeEligible(HuntingConfig config, HuntRiskEstimate estimate, double ownDamageRatio) =>
        config.AllowGroupMelee && estimate.ExpectedPackEngagers > 0f
        && (estimate.ExpectedRetaliationProbability == 0f || ownDamageRatio <= config.MaxMeleeExpectedDamageRatio * 1.5d);

    internal static bool CanContribute(HunterSnapshot hunter) =>
        NonNegative(hunter.EffectiveHp) > 0d && EffectiveDps(hunter) > 0d;

    internal static double NonNegative(float value) =>
        float.IsFinite(value) && value > 0f ? value : 0d;

    internal static HuntRiskEstimate EvaluateParty(
        AnimalThreatSnapshot animal, IReadOnlyList<HunterSnapshot> hunters, HuntingConfig config,
        RiskModelTuning tuning, Span<double> expectedDamageRatios = default)
    {
        expectedDamageRatios.Clear();
        double targetHp = NonNegative(animal.EffectiveHp);
        double animalSpeed = NonNegative(animal.MoveSpeed);
        double partyDps = 0d;
        double preContactDamage = 0d;
        double weightedRetaliation = 0d;
        double weightedDamagePerHit = 0d;
        double totalExposure = 0d;
        Span<double> damageFactors = hunters.Count <= 32 ? stackalloc double[hunters.Count] : new double[hunters.Count];
        damageFactors.Clear();

        for (int i = 0; i < hunters.Count; i++)
        {
            HunterSnapshot hunter = hunters[i];
            double hunterHp = NonNegative(hunter.EffectiveHp);
            double dps = EffectiveDps(hunter);
            if (hunterHp == 0d || dps == 0d)
            {
                continue;
            }

            float range = hunter.IsMelee ? MeleeContactRange : (float)NonNegative(hunter.WeaponRange);
            double exposure = hunter.IsMelee ? tuning.MeleeExposureMultiplier : 1d;
            totalExposure += exposure;
            double armor = ArmorDamageMultiplier(animal.IsSharpDamage ? hunter.SharpArmor : hunter.BluntArmor,
                animal.ArmorPenetration, tuning.MinimumArmorDamageMultiplier);
            damageFactors[i] = exposure * armor / (hunterHp * tuning.DownedDamageRatioThreshold);
            partyDps += dps;
            weightedRetaliation += dps * ComputePerHitRetaliationChance(animal, hunter, range);
            weightedDamagePerHit += dps * hunter.WeaponDps;

            if (!hunter.IsMelee)
            {
                double standoff = animalSpeed > 0d ? Math.Max(0d, range - MeleeContactRange) / animalSpeed : 0d;
                preContactDamage += dps * (standoff + tuning.RangedKiteGraceSeconds);
            }
        }

        if (partyDps == 0d || targetHp == 0d)
        {
            return new HuntRiskEstimate(0f, 0f, 0f, 0f, 0f, false);
        }

        // Cadence is absent from the snapshot. Use one attack per second to translate raw DPS into damage per hit.
        double expectedHits = Math.Max(1d, targetHp / (weightedDamagePerHit / partyDps));
        double chancePerHit = weightedRetaliation / partyDps;
        double retaliation = chancePerHit >= 1d ? 1d : -double.ExpM1(expectedHits * double.LogP1(-chancePerHit));
        int nearby = Math.Max(0, animal.NearbySameSpeciesCount);
        double packChance = tuning.PackRevengeProbabilityPerNearbyMember;
        float engagers = (float)(1d + nearby * packChance);
        float timeToKill = ToFiniteFloat(targetHp / partyDps);
        if (retaliation <= 0d)
        {
            return new HuntRiskEstimate(1f, 0f, engagers, timeToKill, 0f, true);
        }

        // The snapshots describe one animal. Treat each pack member as having the same combat stats.
        double damagePerContactSecond = NonNegative(animal.MeleeDps) / totalExposure;
        var outcomes = new PackOutcomes(targetHp, preContactDamage, damagePerContactSecond / partyDps,
            tuning.DamageVarianceFactor);
        outcomes.Accumulate(nearby, packChance, damageFactors);

        double meanIncomingDamage = outcomes.WeightedDamage / outcomes.TotalWeight;
        double maxDamageRatio = 0d;
        for (int i = 0; i < damageFactors.Length; i++)
        {
            double ratio = meanIncomingDamage * damageFactors[i];
            maxDamageRatio = Math.Max(maxDamageRatio, ratio);
            if (!expectedDamageRatios.IsEmpty)
            {
                expectedDamageRatios[i] = ratio;
            }
        }

        double survivalOnRetaliation = Math.Clamp(outcomes.WeightedSurvival / outcomes.TotalWeight, 0d, 1d);
        float survival = (float)(1d - retaliation * (1d - survivalOnRetaliation));
        return new HuntRiskEstimate(survival, (float)retaliation, engagers, timeToKill, ToFiniteFloat(maxDamageRatio),
            survival >= config.TargetSuccessProbability);
    }

    private static double EffectiveDps(HunterSnapshot hunter) =>
        NonNegative(hunter.WeaponDps) * UnitInterval(hunter.AccuracyAtEngagementRange);

    private static double UnitInterval(float value) => Math.Min(NonNegative(value), 1d);

    private static float ToFiniteFloat(double value) => (float)Math.Min(value, float.MaxValue);

    private static double ArmorDamageMultiplier(float armor, float penetration, float minimum)
    {
        double effectiveArmor = Math.Max(0d, NonNegative(armor) - NonNegative(penetration));
        return Math.Max(minimum, 1d - 0.5d * effectiveArmor);
    }

    private struct PackOutcomes(double targetHp, double preContactDamage, double contactDamageScale, double variance)
    {
        public double TotalWeight { get; private set; }
        public double WeightedDamage { get; private set; }
        public double WeightedSurvival { get; private set; }

        public void Accumulate(int nearby, double chance, ReadOnlySpan<double> damageFactors)
        {
            if (nearby == 0 || chance == 0d || chance == 1d)
            {
                AddOutcome(chance == 1d ? nearby : 0, 1d, damageFactors);
                return;
            }

            // Recur outward from the binomial mode so large packs do not underflow before reaching likely outcomes.
            int mode = (int)((nearby + 1d) * chance);
            AddOutcome(mode, 1d, damageFactors);
            double odds = chance / (1d - chance);
            double weight = 1d;
            for (int k = mode; k > 0; k--)
            {
                weight *= k / (nearby - k + 1d) / odds;
                if (weight < 1e-16d)
                {
                    break;
                }

                AddOutcome(k - 1, weight, damageFactors);
            }

            weight = 1d;
            for (int k = mode; k < nearby; k++)
            {
                weight *= (nearby - k) / (k + 1d) * odds;
                if (weight < 1e-16d)
                {
                    break;
                }

                AddOutcome(k + 1, weight, damageFactors);
            }
        }

        private void AddOutcome(int activatedPackMembers, double weight, ReadOnlySpan<double> damageFactors)
        {
            double engagers = 1d + activatedPackMembers;
            double remainingHp = Math.Max(0d, targetHp * engagers - preContactDamage);
            double incomingDamage = remainingHp * engagers * contactDamageScale;
            double survival = 1d;
            foreach (double factor in damageFactors)
            {
                double ratio = incomingDamage * factor;
                // Log-logistic damage variation gives a smooth transition around the downing threshold.
                survival *= variance > 0d ? 1d / (1d + Math.Pow(ratio, 1d / variance)) : ratio < 1d ? 1d : 0d;
            }

            TotalWeight += weight;
            WeightedDamage += weight * incomingDamage;
            WeightedSurvival += weight * survival;
        }
    }
}
