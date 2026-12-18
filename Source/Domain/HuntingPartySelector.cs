using System;
using System.Collections.Generic;

namespace OptimalHunting.Domain;

public static class HuntingPartySelector
{
    public static PartySelectionResult SelectAutoParty(
        AnimalThreatSnapshot animal, IReadOnlyList<HunterSnapshot> candidates, HuntingConfig config,
        RiskModelTuning? tuning = null) =>
        SelectParty(animal, candidates, null, config.Normalized(), (tuning ?? RiskModelTuning.Default).Normalized());

    public static PartySelectionResult SelectFixedCountParty(
        AnimalThreatSnapshot animal, IReadOnlyList<HunterSnapshot> candidates, int requestedCount,
        HuntingConfig config, RiskModelTuning? tuning = null) =>
        SelectParty(animal, candidates, requestedCount, config.Normalized(), (tuning ?? RiskModelTuning.Default).Normalized());

    private static PartySelectionResult SelectParty(
        AnimalThreatSnapshot animal, IReadOnlyList<HunterSnapshot> candidates, int? requestedCount,
        HuntingConfig config, RiskModelTuning tuning)
    {
        var party = new List<HunterSnapshot>();
        HuntRiskEstimate risk = HuntRiskEvaluator.EvaluateParty(animal, party, config, tuning);
        if (requestedCount is <= 0)
        {
            return CreateResult(party, risk, requestedCount);
        }

        var rankedHunters = new List<RankedHunter>(candidates.Count);
        foreach (HunterSnapshot hunter in candidates)
        {
            if (HuntRiskEvaluator.CanContribute(hunter))
            {
                var soloParty = new[] { hunter };
                rankedHunters.Add(new RankedHunter(hunter, HuntRiskEvaluator.EvaluateParty(animal, soloParty, config, tuning)));
            }
        }

        rankedHunters.Sort(CompareHunters);
        RankedHunter? bestSolo = null;
        if (requestedCount is null or 1)
        {
            foreach (RankedHunter candidate in rankedHunters)
            {
                if (!candidate.Hunter.IsMelee || HuntRiskEvaluator.IsSoloMeleeEligible(candidate.Hunter, config, candidate.Risk))
                {
                    bestSolo = candidate;
                    break;
                }
            }

            if (requestedCount == 1 || bestSolo?.Risk.MeetsTargetThreshold == true)
            {
                if (bestSolo is { } solo)
                {
                    party.Add(solo.Hunter);
                    risk = solo.Risk;
                }

                return CreateResult(party, risk, requestedCount);
            }
        }

        // Choose the best-ranked seed that can form an eligible pair. A melee seed can be safe with a partner.
        RankedHunter? fallback = requestedCount is null ? bestSolo : null;
        foreach (RankedHunter seed in rankedHunters)
        {
            if (seed.Hunter.IsMelee && !config.AllowGroupMelee)
            {
                continue;
            }

            if (requestedCount is not null && fallback is null
                && (!seed.Hunter.IsMelee || HuntRiskEvaluator.IsGroupMeleeEligible(
                    config, seed.Risk, seed.Risk.MaxHunterExpectedDamageRatio)))
            {
                fallback = seed;
            }

            party.Add(seed.Hunter);
            RankedHunter? partner = FindPartner(animal, rankedHunters, party, config, tuning);
            if (partner is { } second)
            {
                party.Add(second.Hunter);
                risk = second.Risk;
                break;
            }

            party.Clear();
        }

        if (party.Count == 0 && fallback is { } single)
        {
            party.Add(single.Hunter);
            risk = single.Risk;
        }

        while (party.Count >= 2 && (requestedCount is int count ? party.Count < count : !risk.MeetsTargetThreshold))
        {
            if (FindPartner(animal, rankedHunters, party, config, tuning) is not { } next)
            {
                break;
            }

            party.Add(next.Hunter);
            risk = next.Risk;
        }

        return CreateResult(party, risk, requestedCount);
    }

    private static RankedHunter? FindPartner(
        AnimalThreatSnapshot animal, List<RankedHunter> candidates, List<HunterSnapshot> party,
        HuntingConfig config, RiskModelTuning tuning)
    {
        RankedHunter? best = null;
        int candidateIndex = party.Count;
        int trialCount = candidateIndex + 1;
        Span<double> damageRatios = trialCount <= 32 ? stackalloc double[trialCount] : new double[trialCount];
        foreach (RankedHunter candidate in candidates)
        {
            HunterSnapshot hunter = candidate.Hunter;
            if ((hunter.IsMelee && !config.AllowGroupMelee) || ContainsPawn(party, hunter.PawnId))
            {
                continue;
            }

            party.Add(hunter);
            HuntRiskEstimate risk = HuntRiskEvaluator.EvaluateParty(animal, party, config, tuning, damageRatios);
            bool eligible = true;
            for (int i = 0; i < party.Count; i++)
            {
                if (party[i].IsMelee && !HuntRiskEvaluator.IsGroupMeleeEligible(config, risk, damageRatios[i]))
                {
                    eligible = false;
                    break;
                }
            }

            party.RemoveAt(candidateIndex);
            var trial = new RankedHunter(hunter, risk);
            if (eligible && (best is null || CompareHunters(trial, best.Value) < 0))
            {
                best = trial;
            }
        }

        return best;
    }

    private static bool ContainsPawn(List<HunterSnapshot> party, int pawnId)
    {
        foreach (HunterSnapshot hunter in party)
        {
            if (hunter.PawnId == pawnId)
            {
                return true;
            }
        }

        return false;
    }

    private static int CompareHunters(RankedHunter left, RankedHunter right)
    {
        int byProbability = right.Risk.ZeroDownedProbability.CompareTo(left.Risk.ZeroDownedProbability);
        if (byProbability != 0)
        {
            return byProbability;
        }

        int byDamage = left.Risk.MaxHunterExpectedDamageRatio.CompareTo(right.Risk.MaxHunterExpectedDamageRatio);
        if (byDamage != 0)
        {
            return byDamage;
        }

        int byDistance = HuntRiskEvaluator.NonNegative(left.Hunter.DistanceToTarget)
            .CompareTo(HuntRiskEvaluator.NonNegative(right.Hunter.DistanceToTarget));
        return byDistance != 0 ? byDistance : left.Hunter.PawnId.CompareTo(right.Hunter.PawnId);
    }

    private static PartySelectionResult CreateResult(List<HunterSnapshot> party, HuntRiskEstimate risk, int? requestedCount) =>
        new(party.ConvertAll(hunter => hunter.PawnId), risk, risk.MeetsTargetThreshold, requestedCount,
            requestedCount is int count ? party.Count < count : !risk.MeetsTargetThreshold);

    private readonly record struct RankedHunter(HunterSnapshot Hunter, HuntRiskEstimate Risk);
}
