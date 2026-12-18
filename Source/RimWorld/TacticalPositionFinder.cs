using System;
using System.Collections.Generic;
using OptimalHunting.Domain;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalHunting;

internal static class TacticalPositionFinder
{
    private const int MaxRadialSamples = 384;
    // The largest vanilla death explosion reaches 4.9 tiles.
    private const float DeathExplosionStandoff = 6.5f;

    public static bool TryFindTacticalPosition(Pawn hunter, Pawn victim, Verb attackVerb, HuntingConfig config,
        IReadOnlyList<IntVec3>? friendlyShooterPositions, out IntVec3 bestCell) =>
        TryFindTacticalPosition(hunter, victim, attackVerb, config, friendlyShooterPositions,
            attackVerb.EffectiveRange, out bestCell);

    internal static bool TryFindTacticalPosition(Pawn hunter, Pawn victim, Verb attackVerb, HuntingConfig config,
        IReadOnlyList<IntVec3>? friendlyShooterPositions, float maxRangeFromTarget, out IntVec3 bestCell)
    {
        bestCell = IntVec3.Invalid;
        if (hunter.Map is not { } map || !CombatSnapshotMapper.IsHuntableAnimal(victim, map))
            return false;

        bool isMelee = attackVerb.verbProps.IsMeleeAttack;
        float range = Math.Min(attackVerb.EffectiveRange, maxRangeFromTarget);
        if (isMelee)
            range = Math.Min(range, 1.42f);
        float weaponMinRange = attackVerb.verbProps.EffectiveMinRange(victim, hunter);
        float minimumSafeDistance = !isMelee && victim.RaceProps?.DeathActionWorker?.DangerousInMelee == true
            ? DeathExplosionStandoff
            : 0f;
        float minRange = Math.Max(weaponMinRange, minimumSafeDistance);
        if (!float.IsFinite(range) || range <= 0f || minRange > range
            || !CombatSnapshotMapper.TryMapHunter(hunter, victim, config, out HunterSnapshot? hunterSnapshot))
        {
            return false;
        }

        List<GridPoint>? pack = config.EnablePackAvoidance ? new List<GridPoint>() : null;
        AnimalThreatSnapshot threat = CombatSnapshotMapper.MapAnimal(victim, pack);
        float retaliation = victim.Downed ? 0f
            : HuntRiskEvaluator.ComputePerHitRetaliationChance(threat, hunterSnapshot, range);

        GridPoint[] shooters = Array.Empty<GridPoint>();
        if (friendlyShooterPositions is { Count: > 0 })
        {
            shooters = new GridPoint[friendlyShooterPositions.Count];
            for (int i = 0; i < shooters.Length; i++)
                shooters[i] = ToGridPoint(friendlyShooterPositions[i]);
        }

        IntVec3 target = victim.Position;
        var context = new TacticalPositionContext(ToGridPoint(hunter.Position), ToGridPoint(target),
            map.Size.x, map.Size.z, range, weaponMinRange, isMelee, retaliation,
            (IReadOnlyList<GridPoint>?)pack ?? Array.Empty<GridPoint>(), shooters)
        {
            MinimumSafeDistance = minimumSafeDistance
        };

        float radialRange = Math.Min(range, MathF.BitDecrement(GenRadial.MaxRadialPatternRadius));
        int count = GenRadial.NumCellsInRadius(radialRange);
        int stride = Math.Max(1, (count - 1 + MaxRadialSamples - 1) / MaxRadialSamples);
        var candidates = new List<TacticalCellCandidate>(Math.Min(count, MaxRadialSamples + 1));
        AddCandidate(hunter.Position);
        for (int i = 1; i < count; i += stride)
        {
            IntVec3 cell = target + GenRadial.RadialPattern[i];
            if (cell != hunter.Position)
                AddCandidate(cell);
        }

        if (!TacticalPositionScorer.TrySelectBestPosition(candidates, context, config, out GridPoint best))
            return false;

        bestCell = new IntVec3(best.X, target.y, best.Z);
        return true;

        void AddCandidate(IntVec3 cell)
        {
            float distanceSquared = cell.DistanceToSquared(target);
            if (distanceSquared == 0f || distanceSquared < minRange * minRange || distanceSquared > range * range
                || !cell.InBounds(map) || !cell.Standable(map) || !cell.WalkableBy(map, hunter)
                || !cell.InAllowedArea(hunter) || cell.Fogged(map) || new TargetInfo(cell, map, false).IsBurning()
                || PawnUtility.KnownDangerAt(cell, map, hunter)
                || !map.pawnDestinationReservationManager.CanReserve(cell, hunter, false)
                || !GenSight.LineOfSight(cell, target, map) || !attackVerb.CanHitTargetFrom(cell, victim)
                || !hunter.CanReach(cell, PathEndMode.OnCell, Danger.Some))
            {
                return;
            }

            float cover = retaliation > 0f ? CoverUtility.TotalSurroundingCoverScore(cell, map) : 0f;
            candidates.Add(new TacticalCellCandidate(ToGridPoint(cell), cover, true, true));
        }
    }

    private static GridPoint ToGridPoint(IntVec3 cell) => new(cell.x, cell.z);
}
