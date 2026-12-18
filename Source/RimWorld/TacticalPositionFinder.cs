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
        IReadOnlyList<GridPoint> friendlyShooterPositions, IReadOnlyList<GridPoint> friendlyMeleePositions,
        out IntVec3 bestCell) =>
        TryFindTacticalPosition(hunter, victim, attackVerb, config, friendlyShooterPositions,
            attackVerb.EffectiveRange, out bestCell, friendlyMeleePositions);

    internal static bool TryFindTacticalPosition(Pawn hunter, Pawn victim, Verb attackVerb, HuntingConfig config,
        IReadOnlyList<GridPoint>? friendlyShooterPositions, float maxRangeFromTarget, out IntVec3 bestCell,
        IReadOnlyList<GridPoint>? friendlyMeleePositions = null)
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
            || !CombatSnapshotMapper.TryMapHunter(hunter, victim, config, out HunterSnapshot? hunterSnapshot,
                requireTargetReservation: friendlyShooterPositions == null))
        {
            return false;
        }

        List<GridPoint>? pack = config.EnablePackAvoidance ? new List<GridPoint>() : null;
        AnimalThreatSnapshot threat = CombatSnapshotMapper.MapAnimal(victim, pack);
        float retaliation = victim.Downed ? 0f
            : HuntRiskEvaluator.ComputePerHitRetaliationChance(threat, hunterSnapshot, range);

        IReadOnlyList<GridPoint> shooters = friendlyShooterPositions ?? Array.Empty<GridPoint>();

        IntVec3 target = victim.Position;
        var context = new TacticalPositionContext(ToGridPoint(hunter.Position), ToGridPoint(target),
            map.Size.x, map.Size.z, range, weaponMinRange, isMelee, retaliation,
            (IReadOnlyList<GridPoint>?)pack ?? Array.Empty<GridPoint>(), shooters, friendlyMeleePositions)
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

            for (int i = 0; i < shooters.Count; i++)
            {
                GridPoint shooter = shooters[i];
                if (ToGridPoint(cell) == shooter
                    || !TacticalPositionScorer.HasSafeShotSpacing(ToGridPoint(cell), shooter, ToGridPoint(target)))
                    return;
            }

            float cover = retaliation > 0f ? CoverUtility.TotalSurroundingCoverScore(cell, map) : 0f;
            candidates.Add(new TacticalCellCandidate(ToGridPoint(cell), cover, true, true));
        }
    }

    internal const float RallyArrivalRadius = 3f;
    private const float RallyThreatClearance = 12f;

    internal static bool TryFindRallyCell(Pawn victim, IReadOnlyList<Pawn> members, HuntingConfig config,
        out IntVec3 rallyCell, GridPoint? currentRallyCell = null)
    {
        Map map = victim.Map;
        IntVec3 target = victim.Position;
        var pack = new List<GridPoint>();
        AnimalThreatSnapshot threat = CombatSnapshotMapper.MapAnimal(victim, pack);
        bool retaliatory = threat.BaseManhunterOnDamageChance > 0f || threat.IsScaria;
        bool dangerous = !victim.Downed && retaliatory;
        float packClearance = RallyThreatClearance + RallyArrivalRadius;
        float clearance = dangerous ? packClearance : RallyArrivalRadius + 1f;
        GridPoint targetPoint = ToGridPoint(target);
        if (currentRallyCell is { } current && HasClearance(current))
        {
            rallyCell = new IntVec3(current.X, target.y, current.Z);
            return true;
        }

        float range = Math.Min(30f, MathF.BitDecrement(GenRadial.MaxRadialPatternRadius));
        var context = new TacticalPositionContext(ToGridPoint(members[0].Position), targetPoint,
            map.Size.x, map.Size.z, range, 0f, false, dangerous ? 1f : 0f, pack, Array.Empty<GridPoint>())
        {
            MinimumSafeDistance = clearance
        };

        rallyCell = IntVec3.Invalid;
        float bestScore = float.NegativeInfinity;
        int count = GenRadial.NumCellsInRadius(range);
        int stride = Math.Max(1, count / MaxRadialSamples);
        for (int i = 1; i < count; i += stride)
        {
            IntVec3 cell = target + GenRadial.RadialPattern[i];
            GridPoint point = ToGridPoint(cell);
            float score = TacticalPositionScorer.ScoreCell(new TacticalCellCandidate(point, 0f, true, true), context, config);
            if (score <= bestScore || !cell.InBounds(map) || !cell.Standable(map))
                continue;

            if (!HasClearance(point))
                continue;

            bool reachable = true;
            foreach (Pawn member in members)
            {
                if (IsRallyDestination(cell, member, map))
                    continue;
                reachable = false;
                break;
            }

            if (reachable)
            {
                bestScore = score;
                rallyCell = cell;
            }
        }

        return rallyCell.IsValid;

        bool HasClearance(GridPoint point)
        {
            if (point.DistanceSquaredTo(targetPoint) < clearance * clearance)
                return false;

            if (retaliatory)
            {
                foreach (GridPoint member in pack)
                {
                    if (member.DistanceSquaredTo(point) < packClearance * packClearance)
                        return false;
                }
            }
            return true;
        }
    }

    internal static bool TryFindRallyDestination(Pawn pawn, GridPoint rallyPoint, out IntVec3 destination)
    {
        Map map = pawn.Map;
        var center = new IntVec3(rallyPoint.X, 0, rallyPoint.Z);
        int count = GenRadial.NumCellsInRadius(RallyArrivalRadius);
        for (int i = 0; i < count; i++)
        {
            IntVec3 cell = center + GenRadial.RadialPattern[i];
            if (IsRallyDestination(cell, pawn, map) && cell.GetFirstPawn(map) is null)
            {
                destination = cell;
                return true;
            }
        }

        destination = IntVec3.Invalid;
        return false;
    }

    private static bool IsRallyDestination(IntVec3 cell, Pawn pawn, Map map) =>
        cell.InBounds(map) && cell.Standable(map) && cell.WalkableBy(map, pawn) && cell.InAllowedArea(pawn)
        && !cell.Fogged(map) && !new TargetInfo(cell, map, false).IsBurning()
        && !PawnUtility.KnownDangerAt(cell, map, pawn)
        && map.pawnDestinationReservationManager.CanReserve(cell, pawn, false)
        && pawn.CanReach(cell, PathEndMode.OnCell, Danger.Some);

    internal static GridPoint ToGridPoint(IntVec3 cell) => new(cell.x, cell.z);
}
