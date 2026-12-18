using System;
using System.Collections.Generic;

namespace OptimalHunting.Domain;

public static class HuntRiskEvaluator
{
    private const float MeleeContactRange = 1.5f;
    private static readonly HuntRiskEstimate UnsafeThreat = new(0f, 1f, 0f, 0f, 1f, false);

    public static float ComputePerHitRetaliationChance(
        AnimalThreatSnapshot animal, HunterSnapshot hunter, float engagementDistance)
    {
        if (animal.IsScaria || !IsFiniteNonNegative(animal.BaseManhunterOnDamageChance))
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
        IReadOnlyList<PackMemberThreatSnapshot>? pack = animal.NearbyPackMembers;
        int nearby = pack?.Count ?? animal.NearbySameSpeciesCount;
        if (!HasValidCombatStats(animal.EffectiveHp, animal.MeleeDps, animal.ArmorPenetration)
            || !IsFiniteNonNegative(animal.MoveSpeed)
            || !IsFiniteNonNegative(animal.BaseManhunterOnDamageChance) || nearby < 0)
        {
            return UnsafeThreat;
        }

        double packHp = animal.EffectiveHp;
        if (pack is { Count: > 0 })
        {
            packHp = 0d;
            for (int i = 0; i < nearby; i++)
            {
                PackMemberThreatSnapshot member = pack[i];
                if (!HasValidCombatStats(member.EffectiveHp, member.MeleeDps, member.ArmorPenetration))
                {
                    return UnsafeThreat;
                }

                packHp += member.EffectiveHp;
            }

            packHp /= nearby;
        }

        double targetHp = animal.EffectiveHp;
        double animalSpeed = animal.MoveSpeed;
        double partyDps = 0d;
        double preContactDamage = 0d;
        double weightedRetaliation = 0d;
        double landedHitsPerSecond = 0d;
        double totalExposure = 0d;
        Span<ContactDamage> damageFactors = hunters.Count <= 32
            ? stackalloc ContactDamage[hunters.Count]
            : new ContactDamage[hunters.Count];
        damageFactors.Clear();

        for (int i = 0; i < hunters.Count; i++)
        {
            HunterSnapshot hunter = hunters[i];
            double hunterHp = NonNegative(hunter.EffectiveHp);
            double accuracy = UnitInterval(hunter.AccuracyAtEngagementRange);
            double dps = NonNegative(hunter.WeaponDps) * accuracy;
            if (hunterHp == 0d || dps == 0d)
            {
                continue;
            }

            float range = hunter.IsMelee ? MeleeContactRange : (float)NonNegative(hunter.WeaponRange);
            double exposure = hunter.IsMelee ? tuning.MeleeExposureMultiplier : 1d;
            totalExposure += exposure;
            double targetDamage = DamageThroughArmor(hunter, animal.MeleeDps, animal.ArmorPenetration,
                animal.IsSharpDamage, tuning.MinimumArmorDamageMultiplier);
            double packDamage = targetDamage;
            if (pack is { Count: > 0 })
            {
                packDamage = 0d;
                for (int memberIndex = 0; memberIndex < nearby; memberIndex++)
                {
                    PackMemberThreatSnapshot member = pack[memberIndex];
                    packDamage += DamageThroughArmor(hunter, member.MeleeDps, member.ArmorPenetration,
                        member.IsSharpDamage, tuning.MinimumArmorDamageMultiplier);
                }

                packDamage /= nearby;
            }

            double exposurePerDowningHp = exposure / (hunterHp * tuning.DownedDamageRatioThreshold);
            damageFactors[i] = new ContactDamage(targetDamage * exposurePerDowningHp, packDamage * exposurePerDowningHp);
            partyDps += dps;
            landedHitsPerSecond += accuracy;
            weightedRetaliation += accuracy * ComputePerHitRetaliationChance(animal, hunter, range);

            if (!hunter.IsMelee)
            {
                double standoff = animalSpeed > 0d ? Math.Max(0d, range - MeleeContactRange) / animalSpeed : 0d;
                double hunterSpeed = NonNegative(hunter.MoveSpeed);
                double kiteFraction = animalSpeed > 0d ? Math.Min(1d, hunterSpeed / animalSpeed)
                    : hunterSpeed > 0d ? 1d : 0d;
                preContactDamage += dps * (standoff + kiteFraction * tuning.RangedKiteGraceSeconds);
            }
        }

        if (partyDps == 0d)
        {
            return new HuntRiskEstimate(0f, 0f, 0f, 0f, 0f, false);
        }

        // Cadence is absent from the snapshot. Use one attack per second to translate raw DPS into damage per hit.
        double expectedHits = targetHp / (partyDps / landedHitsPerSecond);
        double chancePerHit = weightedRetaliation / landedHitsPerSecond;
        double retaliation = chancePerHit >= 1d ? 1d : -double.ExpM1(expectedHits * double.LogP1(-chancePerHit));
        double packChance = tuning.PackRevengeProbabilityPerNearbyMember;
        float engagers = (float)(1d + nearby * packChance);
        float timeToKill = ToFiniteFloat(targetHp / partyDps);
        if (retaliation <= 0d)
        {
            return new HuntRiskEstimate(1f, 0f, engagers, timeToKill, 0f, true);
        }

        // Each binomial outcome represents all subsets with that many active pack members.
        // Use mean pack HP and mean damage through each hunter's armor to represent those subsets.
        var outcomes = new PackOutcomes(targetHp, packHp, preContactDamage, partyDps * totalExposure,
            tuning.DamageVarianceFactor);
        outcomes.Accumulate(nearby, packChance, damageFactors);

        double meanContact = outcomes.WeightedContact / outcomes.TotalWeight;
        double meanPackContact = outcomes.WeightedPackContact / outcomes.TotalWeight;
        double maxDamageRatio = 0d;
        for (int i = 0; i < damageFactors.Length; i++)
        {
            double ratio = meanContact * damageFactors[i].Target + meanPackContact * damageFactors[i].Pack;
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

    private static bool IsFiniteNonNegative(float value) => float.IsFinite(value) && value >= 0f;

    private static bool HasValidCombatStats(float hp, float dps, float penetration) =>
        float.IsFinite(hp) && hp > 0f && IsFiniteNonNegative(dps) && IsFiniteNonNegative(penetration);

    private static double DamageThroughArmor(
        HunterSnapshot hunter, float dps, float penetration, bool isSharp, float minimum) =>
        dps * ArmorDamageMultiplier(isSharp ? hunter.SharpArmor : hunter.BluntArmor, penetration, minimum);

    private static double EffectiveDps(HunterSnapshot hunter) =>
        NonNegative(hunter.WeaponDps) * UnitInterval(hunter.AccuracyAtEngagementRange);

    private static double UnitInterval(float value) => Math.Min(NonNegative(value), 1d);

    private static float ToFiniteFloat(double value) => (float)Math.Min(value, float.MaxValue);

    private static double ArmorDamageMultiplier(float armor, float penetration, float minimum)
    {
        double effectiveArmor = Math.Max(0d, NonNegative(armor) - NonNegative(penetration));
        return Math.Max(minimum, 1d - 0.5d * effectiveArmor);
    }

    private readonly record struct ContactDamage(double Target, double Pack);

    private struct PackOutcomes(
        double targetHp, double packHp, double preContactDamage, double contactScale, double variance)
    {
        public double TotalWeight { get; private set; }
        public double WeightedContact { get; private set; }
        public double WeightedPackContact { get; private set; }
        public double WeightedSurvival { get; private set; }

        public void Accumulate(int nearby, double chance, ReadOnlySpan<ContactDamage> damageFactors)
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

        private void AddOutcome(int activatedPackMembers, double weight, ReadOnlySpan<ContactDamage> damageFactors)
        {
            double remainingHp = Math.Max(0d, targetHp + packHp * activatedPackMembers - preContactDamage);
            double contact = remainingHp / contactScale;
            double packContact = contact * activatedPackMembers;
            double survival = 1d;
            foreach (ContactDamage damage in damageFactors)
            {
                double ratio = contact * damage.Target + packContact * damage.Pack;
                // Log-logistic damage variation gives a smooth transition around the downing threshold.
                survival *= variance > 0d ? 1d / (1d + Math.Pow(ratio, 1d / variance)) : ratio < 1d ? 1d : 0d;
            }

            TotalWeight += weight;
            WeightedContact += weight * contact;
            WeightedPackContact += weight * packContact;
            WeightedSurvival += weight * survival;
        }
    }
}
