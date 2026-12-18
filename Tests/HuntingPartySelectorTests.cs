using System.Linq;
using OptimalHunting.Domain;
using static HuntRiskEvaluatorTests;

internal static class HuntingPartySelectorTests
{
    internal static void Run()
    {
        NearbyPackMembersRequireReinforcements();
        HigherThresholdRequiresAtLeastAsManyHunters();
        FixedCountRanksMarginalRiskAndBreaksTies();
        FixedCountDistinguishesShortageFromRisk();
        SelectorsHonorSeparateMeleeSettings();
    }

    private static void NearbyPackMembersRequireReinforcements()
    {
        var prey = Prey() with { IsScaria = true };
        var config = new HuntingConfig();
        HunterSnapshot[] hunters = [RangedHunter(1), RangedHunter(2), RangedHunter(3)];
        var solo = HuntingPartySelector.SelectAutoParty(prey, hunters, config);
        var pack = HuntingPartySelector.SelectAutoParty(prey with { NearbySameSpeciesCount = 1 }, hunters, config);
        Check(solo.MeetsTargetThreshold && solo.SelectedHunterIds.Count == 1
            && pack.MeetsTargetThreshold && !pack.InsufficientHunters && pack.SelectedHunterIds.Count == 2,
            "Auto calls a second hunter when revenge from a nearby pack member makes solo hunting unsafe");
    }

    private static void HigherThresholdRequiresAtLeastAsManyHunters()
    {
        var prey = Prey() with { IsScaria = true };
        HunterSnapshot[] hunters = [RangedHunter(1), RangedHunter(2), RangedHunter(3)];
        var config = new HuntingConfig();
        var counts = new[] { 0.80f, 0.90f, 0.95f }.Select(target =>
        {
            var result = HuntingPartySelector.SelectAutoParty(prey, hunters, config with { TargetSuccessProbability = target });
            Check(result.MeetsTargetThreshold && result.RiskEstimate.ZeroDownedProbability >= target,
                "Auto meets each configured probability when the colony has enough hunters");
            return result.SelectedHunterIds.Count;
        });
        Check(counts.SequenceEqual(new[] { 1, 1, 2 }),
            "Raising the threshold from 90% to 95% makes the same hunt require another hunter");
    }

    private static void FixedCountRanksMarginalRiskAndBreaksTies()
    {
        var prey = Prey() with { IsScaria = true, NearbySameSpeciesCount = 1 };
        var weaker = RangedHunter(1);
        var stronger = RangedHunter(7) with { WeaponDps = 18f };
        var equallyStrong = stronger with { PawnId = 2 };
        var config = new HuntingConfig();
        var forward = HuntingPartySelector.SelectFixedCountParty(prey, [weaker, stronger, equallyStrong], 2, config);
        var reversed = HuntingPartySelector.SelectFixedCountParty(prey, [equallyStrong, stronger, weaker], 2, config);
        Check(forward.SelectedHunterIds.SequenceEqual(new[] { 2, 7 }) && forward.RequestedCount == 2
            && reversed.SelectedHunterIds.SequenceEqual(forward.SelectedHunterIds),
            "Manual-N picks the strongest hunters and breaks identical rankings by pawn ID regardless of input order");

        var nearer = stronger with { DistanceToTarget = 3f };
        var distanceTie = HuntingPartySelector.SelectFixedCountParty(prey, [equallyStrong, nearer], 1, config);
        Check(distanceTie.SelectedHunterIds.SequenceEqual(new[] { 7 }),
            "When predicted survival and damage tie, the nearer hunter takes precedence");
    }

    private static void FixedCountDistinguishesShortageFromRisk()
    {
        var prey = Prey() with { IsScaria = true, NearbySameSpeciesCount = 3, MeleeDps = 30f };
        var hunter = RangedHunter();
        var config = new HuntingConfig();
        var fullButRisky = HuntingPartySelector.SelectFixedCountParty(prey, [hunter], 1, config);
        var shortParty = HuntingPartySelector.SelectFixedCountParty(prey, [hunter, hunter with { EffectiveHp = 0f }], 2, config);
        var auto = HuntingPartySelector.SelectAutoParty(prey, [hunter], config);
        var noneRequested = HuntingPartySelector.SelectFixedCountParty(prey, [hunter], 0, config);
        Check(!fullButRisky.MeetsTargetThreshold && !fullButRisky.InsufficientHunters
            && shortParty.InsufficientHunters && shortParty.SelectedHunterIds.SequenceEqual(new[] { 1 })
            && auto.InsufficientHunters && auto.SelectedHunterIds.SequenceEqual(new[] { 1 })
            && noneRequested.RequestedCount == 0 && noneRequested.SelectedHunterIds.Count == 0,
            "Manual-N reports a headcount shortage while Auto reports failure to reach the risk target");
    }

    private static void SelectorsHonorSeparateMeleeSettings()
    {
        var prey = Prey() with { IsScaria = true };
        var armoredMelee = RangedHunter(3) with { IsMelee = true, SharpArmor = 2f };
        HunterSnapshot[] hunters = [RangedHunter(1), RangedHunter(2), armoredMelee];
        var config = new HuntingConfig { TargetSuccessProbability = 0.95f };
        var solo = HuntingPartySelector.SelectAutoParty(prey, hunters, config);
        var manualSolo = HuntingPartySelector.SelectFixedCountParty(prey, hunters, 1, config);
        Check(solo.SelectedHunterIds.SequenceEqual(new[] { 3 }) && manualSolo.SelectedHunterIds.SequenceEqual(new[] { 3 }),
            "Both selectors can choose a safe solo melee hunter when group melee is disabled");

        var noMelee = config with { AllowSafeSoloMelee = false };
        var groupMelee = noMelee with { AllowGroupMelee = true };
        var autoExcluded = HuntingPartySelector.SelectAutoParty(prey, hunters, noMelee);
        var autoIncluded = HuntingPartySelector.SelectAutoParty(prey, hunters, groupMelee);
        var manualExcluded = HuntingPartySelector.SelectFixedCountParty(prey, hunters, 2, config);
        var manualIncluded = HuntingPartySelector.SelectFixedCountParty(prey, hunters, 2, groupMelee);
        Check(autoExcluded.SelectedHunterIds.SequenceEqual(new[] { 1, 2 })
            && manualExcluded.SelectedHunterIds.SequenceEqual(new[] { 1, 2 })
            && autoIncluded.SelectedHunterIds.SequenceEqual(new[] { 3, 1 })
            && manualIncluded.SelectedHunterIds.SequenceEqual(new[] { 3, 1 }),
            "Auto and Manual-N include safe melee frontliners in groups only when group melee is enabled");
    }
}
