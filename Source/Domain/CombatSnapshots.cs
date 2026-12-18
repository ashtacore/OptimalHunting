using System;
using System.Collections.Generic;
using System.Linq;

namespace OptimalHunting.Domain;

public sealed record AnimalThreatSnapshot(
    int AnimalId,
    float EffectiveHp,
    float MeleeDps,
    float ArmorPenetration,
    float MoveSpeed,
    float BaseManhunterOnDamageChance,
    bool IsScaria,
    int NearbySameSpeciesCount,
    bool IsSharpDamage = true,
    IReadOnlyList<PackMemberThreatSnapshot>? NearbyPackMembers = null);

public readonly record struct PackMemberThreatSnapshot(
    float EffectiveHp,
    float MeleeDps,
    float ArmorPenetration,
    bool IsSharpDamage = true,
    float? MoveSpeed = null);

public sealed record HunterSnapshot(
    int PawnId,
    bool IsMelee,
    float WeaponDps,
    float WeaponRange,
    float ArmorPenetration,
    float AccuracyAtEngagementRange,
    float HuntingStealth,
    float SharpArmor,
    float BluntArmor,
    float EffectiveHp,
    float MoveSpeed,
    float DistanceToTarget,
    float InstigatorManhunterFactor = 1f);

/// <summary>
/// Pack engagers and hunter damage ratios are conditional on retaliation. Time to kill covers the original target.
/// Damage ratios are relative to the configured downing threshold.
/// </summary>
public sealed record HuntRiskEstimate(
    float ZeroDownedProbability,
    float ExpectedRetaliationProbability,
    float ExpectedPackEngagers,
    float ExpectedTimeToKillSeconds,
    float MaxHunterExpectedDamageRatio,
    bool MeetsTargetThreshold);

public sealed record PartySelectionResult(
    IReadOnlyList<int> SelectedHunterIds,
    HuntRiskEstimate RiskEstimate,
    bool MeetsTargetThreshold,
    int? RequestedCount,
    bool InsufficientHunters)
{
    public IReadOnlyList<int> SelectedHunterIds { get; } = Array.AsReadOnly(SelectedHunterIds.ToArray());
}
