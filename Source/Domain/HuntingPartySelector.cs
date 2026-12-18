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

    internal static PartySelectionResult RestoreGroup(
        AnimalThreatSnapshot animal, IReadOnlyList<HunterSnapshot> candidates,
        IReadOnlyList<HunterSnapshot> runningHunters, int? requestedCount, HuntingConfig config) =>
        SelectParty(animal, candidates, requestedCount, config.Normalized(), RiskModelTuning.Default.Normalized(),
            runningHunters);

    private static PartySelectionResult SelectParty(
        AnimalThreatSnapshot animal, IReadOnlyList<HunterSnapshot> candidates, int? requestedCount,
        HuntingConfig config, RiskModelTuning tuning, IReadOnlyList<HunterSnapshot>? runningHunters = null)
    {
        var party = new List<HunterSnapshot>();
        HuntRiskEstimate eligibleRisk = HuntRiskEvaluator.EvaluateParty(animal, party, config, tuning);
        if (requestedCount is <= 0)
        {
            return CreateResult(party, eligibleRisk, requestedCount);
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
        if (runningHunters is { Count: > 0 })
        {
            party.AddRange(runningHunters);
            eligibleRisk = HuntRiskEvaluator.EvaluateParty(animal, party, config, tuning);
            FillParty(animal, rankedHunters, party, requestedCount, config, tuning, ref eligibleRisk, party.Count);
            return CreateResult(party, eligibleRisk, requestedCount);
        }

        RankedHunter? bestSolo = null;
        foreach (RankedHunter candidate in rankedHunters)
        {
            if (!candidate.Hunter.IsMelee || HuntRiskEvaluator.IsSoloMeleeEligible(candidate.Hunter, config, candidate.Risk))
            {
                bestSolo = candidate;
                break;
            }
        }

        if (requestedCount == 1 || (requestedCount is null && bestSolo?.Risk.MeetsTargetThreshold == true))
        {
            if (bestSolo is { } solo)
            {
                party.Add(solo.Hunter);
                eligibleRisk = solo.Risk;
            }

            return CreateResult(party, eligibleRisk, requestedCount);
        }

        // Prefer an eligible pair, keeping the strongest provisional pair if none qualify yet.
        (HunterSnapshot Seed, RankedHunter Partner)? provisionalPair = null;
        int eligibleCount = 0;
        foreach (RankedHunter seed in rankedHunters)
        {
            if (seed.Hunter.IsMelee && !config.AllowGroupMelee)
            {
                continue;
            }

            party.Add(seed.Hunter);
            if (FindPartner(animal, rankedHunters, party, config, tuning) is { } second)
            {
                if (second.IsEligible)
                {
                    party.Add(second.Candidate.Hunter);
                    eligibleCount = party.Count;
                    eligibleRisk = second.Candidate.Risk;
                    break;
                }

                if (provisionalPair is null || CompareRisk(second.Candidate.Risk, provisionalPair.Value.Partner.Risk) < 0)
                {
                    provisionalPair = (seed.Hunter, second.Candidate);
                }
            }

            party.Clear();
        }

        if (party.Count == 0 && provisionalPair is { } pair)
        {
            party.Add(pair.Seed);
            party.Add(pair.Partner.Hunter);
        }

        if (party.Count >= 2)
            FillParty(animal, rankedHunters, party, requestedCount, config, tuning, ref eligibleRisk, eligibleCount);
        if (party.Count == 0 && bestSolo is { } single)
        {
            party.Add(single.Hunter);
            eligibleRisk = single.Risk;
        }

        return CreateResult(party, eligibleRisk, requestedCount);
    }

    private static void FillParty(AnimalThreatSnapshot animal, List<RankedHunter> candidates,
        List<HunterSnapshot> party, int? requestedCount, HuntingConfig config, RiskModelTuning tuning,
        ref HuntRiskEstimate eligibleRisk, int eligibleCount)
    {
        while (party.Count < 2 || (requestedCount is int count ? party.Count < count : !eligibleRisk.MeetsTargetThreshold))
        {
            if (FindPartner(animal, candidates, party, config, tuning) is not { } next)
                break;

            party.Add(next.Candidate.Hunter);
            if (next.IsEligible)
            {
                eligibleCount = party.Count;
                eligibleRisk = next.Candidate.Risk;
            }
        }

        party.RemoveRange(eligibleCount, party.Count - eligibleCount);
    }

    private static (RankedHunter Candidate, bool IsEligible)? FindPartner(
        AnimalThreatSnapshot animal, List<RankedHunter> candidates, List<HunterSnapshot> party,
        HuntingConfig config, RiskModelTuning tuning)
    {
        RankedHunter? best = null;
        bool bestIsEligible = false;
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
            if (best is null || (eligible && !bestIsEligible)
                || (eligible == bestIsEligible && CompareHunters(trial, best.Value) < 0))
            {
                best = trial;
                bestIsEligible = eligible;
            }
        }

        return best is { } candidateResult ? (candidateResult, bestIsEligible) : null;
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
        int byRisk = CompareRisk(left.Risk, right.Risk);
        if (byRisk != 0)
        {
            return byRisk;
        }

        int byDistance = HuntRiskEvaluator.NonNegative(left.Hunter.DistanceToTarget)
            .CompareTo(HuntRiskEvaluator.NonNegative(right.Hunter.DistanceToTarget));
        return byDistance != 0 ? byDistance : left.Hunter.PawnId.CompareTo(right.Hunter.PawnId);
    }

    private static int CompareRisk(HuntRiskEstimate left, HuntRiskEstimate right)
    {
        int byProbability = right.ZeroDownedProbability.CompareTo(left.ZeroDownedProbability);
        return byProbability != 0 ? byProbability : left.MaxHunterExpectedDamageRatio.CompareTo(right.MaxHunterExpectedDamageRatio);
    }

    private static PartySelectionResult CreateResult(List<HunterSnapshot> party, HuntRiskEstimate risk, int? requestedCount) =>
        new(party.ConvertAll(hunter => hunter.PawnId), risk, risk.MeetsTargetThreshold, requestedCount,
            requestedCount is int count ? party.Count < count : !risk.MeetsTargetThreshold);

    private readonly record struct RankedHunter(HunterSnapshot Hunter, HuntRiskEstimate Risk);
}
