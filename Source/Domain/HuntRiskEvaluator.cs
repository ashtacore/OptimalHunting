using System;
using System.Collections.Generic;
using System.Numerics;

namespace OptimalHunting.Domain;

public static class HuntRiskEvaluator
{
    private const float MeleeContactRange = 1.5f;
    private const int ExactPackLimit = 8;
    private static readonly HuntRiskEstimate UnsafeThreat = new(0f, 1f, 0f, 0f, 1f, false);

    public static float ComputePerHitRetaliationChance(
        AnimalThreatSnapshot animal, HunterSnapshot hunter, float engagementDistance)
    {
        if (!IsFiniteNonNegative(animal.BaseManhunterOnDamageChance)
            || !IsFiniteNonNegative(engagementDistance) || !HasValidRetaliationStats(hunter))
        {
            return 1f;
        }

        float distanceFactor = LerpClamped(1f, 30f, 3f, 1f, engagementDistance);
        double baseChance = animal.BaseManhunterOnDamageChance + (animal.IsScaria ? 0.5d : 0d);
        double chance = baseChance * distanceFactor
            * (1d - UnitInterval(hunter.HuntingStealth)) * hunter.InstigatorManhunterFactor;
        return (float)Math.Min(chance, 1d);
    }

    private static float LerpClamped(float from, float to, float start, float end, float value) =>
        start + (end - start) * Math.Clamp((value - from) / (to - from), 0f, 1f);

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

        if (pack is not null)
        {
            foreach (PackMemberThreatSnapshot member in pack)
            {
                if (!HasValidCombatStats(member.EffectiveHp, member.MeleeDps, member.ArmorPenetration)
                    || (member.MoveSpeed is float speed && (!float.IsFinite(speed) || speed <= 0f)))
                {
                    return UnsafeThreat;
                }
            }
        }

        double targetHp = animal.EffectiveHp;
        double partyDps = 0d;
        double weightedRetaliation = 0d;
        double landedHitsPerSecond = 0d;
        double totalExposure = 0d;
        Span<HunterContact> contacts = hunters.Count <= 32
            ? stackalloc HunterContact[hunters.Count]
            : new HunterContact[hunters.Count];
        contacts.Clear();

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

            if (!HasValidRetaliationStats(hunter))
            {
                return UnsafeThreat;
            }

            if (!hunter.IsMelee && !IsFiniteNonNegative(hunter.WeaponRange))
            {
                return UnsafeThreat;
            }

            float range = hunter.IsMelee ? 1f : hunter.WeaponRange;
            double exposure = hunter.IsMelee ? tuning.MeleeExposureMultiplier : 1d;
            totalExposure += exposure;
            double exposurePerDowningHp = exposure / (hunterHp * tuning.DownedDamageRatioThreshold);
            double targetDamage = DamageThroughArmor(hunter, animal.MeleeDps, animal.ArmorPenetration,
                animal.IsSharpDamage, tuning.MinimumArmorDamageMultiplier);
            contacts[i] = new HunterContact(
                targetDamage * exposurePerDowningHp, exposurePerDowningHp,
                hunter.IsMelee ? 0d : dps, Math.Max(0d, range - MeleeContactRange), NonNegative(hunter.MoveSpeed));
            partyDps += dps;
            landedHitsPerSecond += accuracy;
            // RimWorld 1.7.5041 passes -1 to the damage-path roll, which clamps to the 1-tile endpoint.
            weightedRetaliation += accuracy * ComputePerHitRetaliationChance(animal, hunter, 1f);
        }

        if (partyDps == 0d)
        {
            return new HuntRiskEstimate(0f, 0f, 0f, 0f, 0f, false);
        }

        // Cadence is absent from the snapshot. Use one attack per second to translate raw DPS into damage per hit.
        double expectedHits = Math.Max(1d, targetHp / (partyDps / landedHitsPerSecond));
        double chancePerHit = weightedRetaliation / landedHitsPerSecond;
        double retaliation = chancePerHit >= 1d ? 1d : -double.ExpM1(expectedHits * double.LogP1(-chancePerHit));
        double packChance = tuning.PackRevengeProbabilityPerNearbyMember;
        float engagers = (float)(1d + nearby * packChance);
        float timeToKill = ToFiniteFloat(targetHp / partyDps);
        if (retaliation <= 0d)
        {
            return new HuntRiskEstimate(1f, 0f, engagers, timeToKill, 0f, true);
        }

        int explicitCount = packChance > 0d ? pack?.Count ?? 0 : 0;
        bool boundPack = explicitCount > ExactPackLimit;
        Span<double> packHealth = explicitCount <= ExactPackLimit
            ? stackalloc double[explicitCount] : new double[explicitCount];
        Span<double> packSpeeds = stackalloc double[boundPack ? 0 : explicitCount];
        double fastestPackSpeed = animal.MoveSpeed;
        int damageCount = explicitCount * hunters.Count;
        Span<double> packDamage = damageCount <= 256 ? stackalloc double[damageCount] : new double[damageCount];
        if (explicitCount > 0 && pack is not null)
        {
            for (int i = 0; i < explicitCount; i++)
            {
                packHealth[i] = pack[i].EffectiveHp;
                double speed = pack[i].MoveSpeed ?? animal.MoveSpeed;
                fastestPackSpeed = Math.Max(fastestPackSpeed, speed);
                if (!boundPack)
                {
                    packSpeeds[i] = speed;
                }
            }

            // HP, damage after armor, and speed can rank animals differently. Bound each
            // stat independently so every subset of k animals is covered, even across armor types.
            if (boundPack)
            {
                SumStrongestFirst(packHealth);
            }

            for (int i = 0; i < hunters.Count; i++)
            {
                HunterSnapshot hunter = hunters[i];
                Span<double> damage = packDamage.Slice(i * explicitCount, explicitCount);
                for (int j = 0; j < explicitCount; j++)
                {
                    PackMemberThreatSnapshot member = pack[j];
                    damage[j] = DamageThroughArmor(hunter, member.MeleeDps, member.ArmorPenetration,
                        member.IsSharpDamage, tuning.MinimumArmorDamageMultiplier) * contacts[i].ExposurePerDowningHp;
                }

                if (boundPack)
                {
                    SumStrongestFirst(damage);
                }
            }
        }

        Span<double> weightedDamage = hunters.Count <= 32
            ? stackalloc double[hunters.Count] : new double[hunters.Count];
        weightedDamage.Clear();
        var outcomes = new PackOutcomes(animal, partyDps * totalExposure, tuning, contacts,
            packHealth, packSpeeds, fastestPackSpeed, packDamage, weightedDamage);
        if (explicitCount is > 0 and <= ExactPackLimit)
        {
            outcomes.AccumulateExact(packChance);
        }
        else
        {
            outcomes.AccumulateByCount(nearby, packChance);
        }

        double maxDamageRatio = 0d;
        for (int i = 0; i < weightedDamage.Length; i++)
        {
            double ratio = weightedDamage[i] / outcomes.TotalWeight;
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

    private static void SumStrongestFirst(Span<double> values)
    {
        values.Sort();
        values.Reverse();
        for (int i = 1; i < values.Length; i++)
        {
            values[i] += values[i - 1];
        }
    }

    private static bool HasValidRetaliationStats(HunterSnapshot hunter) =>
        IsFiniteNonNegative(hunter.InstigatorManhunterFactor) && IsFiniteNonNegative(hunter.HuntingStealth);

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

    private readonly record struct HunterContact(
        double TargetDamage, double ExposurePerDowningHp, double RangedDps, double StandoffDistance, double MoveSpeed);

    private ref struct PackOutcomes(
        AnimalThreatSnapshot animal, double contactScale, RiskModelTuning tuning, ReadOnlySpan<HunterContact> hunters,
        ReadOnlySpan<double> packHealth, ReadOnlySpan<double> packSpeeds, double fastestPackSpeed,
        ReadOnlySpan<double> packDamage, Span<double> weightedDamage)
    {
        private readonly ReadOnlySpan<HunterContact> hunterContacts = hunters;
        private readonly ReadOnlySpan<double> memberHealth = packHealth;
        private readonly ReadOnlySpan<double> memberSpeeds = packSpeeds;
        private readonly ReadOnlySpan<double> memberDamage = packDamage;
        private readonly Span<double> accumulatedDamage = weightedDamage;

        public double TotalWeight { get; private set; }
        public double WeightedSurvival { get; private set; }

        public void AccumulateExact(double chance)
        {
            int count = memberHealth.Length;
            Span<double> weights = stackalloc double[count + 1];
            for (int k = 0; k <= count; k++)
            {
                weights[k] = Math.Pow(chance, k) * Math.Pow(1d - chance, count - k);
            }

            for (uint mask = 0; mask < (1u << count); mask++)
            {
                double weight = weights[BitOperations.PopCount(mask)];
                if (weight == 0d)
                {
                    continue;
                }

                double hp = animal.EffectiveHp;
                double speed = animal.MoveSpeed;
                for (uint active = mask; active != 0; active &= active - 1)
                {
                    int index = BitOperations.TrailingZeroCount(active);
                    hp += memberHealth[index];
                    speed = Math.Max(speed, memberSpeeds[index]);
                }

                AddOutcome(hp, speed, 0, mask, weight);
            }
        }

        public void AccumulateByCount(int nearby, double chance)
        {
            if (nearby == 0 || chance == 0d || chance == 1d)
            {
                AddCountOutcome(chance == 1d ? nearby : 0, 1d);
                return;
            }

            // Recur outward from the binomial mode so large packs do not underflow before reaching likely outcomes.
            int mode = (int)((nearby + 1d) * chance);
            AddCountOutcome(mode, 1d);
            double odds = chance / (1d - chance);
            double weight = 1d;
            for (int k = mode; k > 0; k--)
            {
                weight *= k / (nearby - k + 1d) / odds;
                if (weight < 1e-16d)
                {
                    break;
                }

                AddCountOutcome(k - 1, weight);
            }

            weight = 1d;
            for (int k = mode; k < nearby; k++)
            {
                weight *= (nearby - k) / (k + 1d) * odds;
                if (weight < 1e-16d)
                {
                    break;
                }

                AddCountOutcome(k + 1, weight);
            }
        }

        private void AddCountOutcome(int count, double weight)
        {
            double hp = animal.EffectiveHp;
            double speed = animal.MoveSpeed;
            if (count > 0)
            {
                hp += memberHealth.IsEmpty ? (double)animal.EffectiveHp * count : memberHealth[count - 1];
                speed = fastestPackSpeed;
            }

            AddOutcome(hp, speed, count, 0, weight);
        }

        private void AddOutcome(double hp, double speed, int count, uint mask, double weight)
        {
            double preContactDamage = 0d;
            foreach (HunterContact hunter in hunterContacts)
            {
                if (hunter.RangedDps == 0d)
                {
                    continue;
                }

                // A zero target speed supplies no modeled approach window. Active neighbors
                // can shorten the opening, so they cannot introduce a standoff in that case.
                double standoff = animal.MoveSpeed > 0f ? hunter.StandoffDistance / speed : 0d;
                double kiteFraction = speed > 0d ? Math.Min(1d, hunter.MoveSpeed / speed)
                    : hunter.MoveSpeed > 0d ? 1d : 0d;
                preContactDamage += hunter.RangedDps * (standoff + kiteFraction * tuning.RangedKiteGraceSeconds);
            }

            double contact = Math.Max(0d, hp - preContactDamage) / contactScale;
            double survival = 1d;
            for (int i = 0; i < hunterContacts.Length; i++)
            {
                double targetDamage = hunterContacts[i].TargetDamage;
                double damage = targetDamage;
                int offset = i * memberHealth.Length;
                if (count > 0)
                {
                    damage += memberHealth.IsEmpty ? targetDamage * count : memberDamage[offset + count - 1];
                }

                for (uint active = mask; active != 0; active &= active - 1)
                {
                    damage += memberDamage[offset + BitOperations.TrailingZeroCount(active)];
                }

                double ratio = contact * damage;
                accumulatedDamage[i] += weight * ratio;
                // Log-logistic damage variation gives a smooth transition around the downing threshold.
                double variance = tuning.DamageVarianceFactor;
                survival *= variance > 0d ? 1d / (1d + Math.Pow(ratio, 1d / variance)) : ratio < 1d ? 1d : 0d;
            }

            TotalWeight += weight;
            WeightedSurvival += weight * survival;
        }
    }
}
