using System;
using System.Collections.Generic;

namespace OptimalHunting.Domain;

public readonly record struct GridPoint(int X, int Z)
{
    public float DistanceSquaredTo(GridPoint other)
    {
        float x = (float)X - other.X;
        float z = (float)Z - other.Z;
        return x * x + z * z;
    }

    public float DistanceTo(GridPoint other) => MathF.Sqrt(DistanceSquaredTo(other));
}

public sealed record TacticalPositionContext(
    GridPoint HunterPos, GridPoint TargetPos, int MapWidth, int MapHeight,
    float WeaponRange, float WeaponMinRange, bool IsMelee, float TargetRetaliationChance,
    IReadOnlyList<GridPoint> NearbyPackPositions, IReadOnlyList<GridPoint> FriendlyShooterPositions,
    IReadOnlyList<GridPoint>? FriendlyMeleePositions = null)
{
    public float MinimumSafeDistance { get; init; }
}

public readonly record struct TacticalCellCandidate(
    GridPoint Pos, float CoverScore, bool HasLineOfSight, bool IsStandableAndReachable);

public static class TacticalPositionScorer
{
    private const float PackClearance = 10f;
    private const float FriendlyFireRadius = 5f;

    public static float ScoreCell(TacticalCellCandidate candidate, TacticalPositionContext context, HuntingConfig config)
    {
        GridPoint cell = candidate.Pos;
        GridPoint target = context.TargetPos;
        float distance = cell.DistanceTo(target);
        float range = context.IsMelee ? Math.Min(context.WeaponRange, 1.42f) : context.WeaponRange;
        float minRange = Math.Max(context.WeaponMinRange, context.MinimumSafeDistance);
        if (!candidate.IsStandableAndReachable || !candidate.HasLineOfSight
            || cell.X < 0 || cell.X >= context.MapWidth || cell.Z < 0 || cell.Z >= context.MapHeight
            || !float.IsFinite(range) || range <= 0f || distance == 0f
            || distance < minRange || distance > range)
        {
            return float.NegativeInfinity;
        }

        bool retaliates = context.TargetRetaliationChance > 0f;
        float preferredRange = Math.Clamp(retaliates && !context.IsMelee ? range * 0.8f : config.CloseInDocileRange,
            minRange, range);
        float score = -32f * MathF.Abs(distance - preferredRange) / range
            - 0.05f * Math.Min(cell.DistanceTo(context.HunterPos), 80f);

        if (retaliates)
        {
            if (!context.IsMelee)
            {
                float lungeRange = Math.Max(8f, range * 0.45f);
                score -= 24f * Math.Max(0f, 1f - distance / lungeRange);
                score += 4f * Math.Clamp(candidate.CoverScore, 0f, 1f);
            }

            if (config.EnablePackAvoidance)
                score += ScorePack(cell, target, distance, context.NearbyPackPositions);
        }

        if (config.EnableMapEdgeHerding)
            score += 6f * EdgeAlignment(cell, context, distance);

        score += ScoreFriendlyFire(cell, target, distance, context.FriendlyShooterPositions);
        if (!context.IsMelee)
            score += ScoreMeleeBlockers(cell, target, distance, context.FriendlyMeleePositions);
        return score;
    }

    public static bool TrySelectBestPosition(IReadOnlyList<TacticalCellCandidate> candidates,
        TacticalPositionContext context, HuntingConfig config, out GridPoint bestPos)
    {
        bestPos = default;
        float bestScore = float.NegativeInfinity;
        for (int i = 0; i < candidates.Count; i++)
        {
            TacticalCellCandidate candidate = candidates[i];
            float score = ScoreCell(candidate, context, config);
            if (!float.IsFinite(score))
                continue;

            GridPoint pos = candidate.Pos;
            if (score > bestScore || (score == bestScore
                && (pos.X < bestPos.X || (pos.X == bestPos.X && pos.Z < bestPos.Z))))
            {
                bestPos = pos;
                bestScore = score;
            }
        }

        return float.IsFinite(bestScore);
    }

    private static float EdgeAlignment(GridPoint cell, TacticalPositionContext context, float distance)
    {
        GridPoint target = context.TargetPos;
        int right = context.MapWidth - 1 - target.X;
        int top = context.MapHeight - 1 - target.Z;
        int horizontal = Math.Min(target.X, right);
        int vertical = Math.Min(target.Z, top);
        int nearest = Math.Min(horizontal, vertical);
        int cornerTolerance = nearest <= 10 ? 3 : 0;
        int x = horizontal <= nearest + cornerTolerance ? Math.Sign(target.X - right) : 0;
        int z = vertical <= nearest + cornerTolerance ? Math.Sign(target.Z - top) : 0;
        float length = MathF.Sqrt(x * x + z * z);
        return length == 0f ? 0f : ((cell.X - target.X) * x + (cell.Z - target.Z) * z) / (distance * length);
    }

    private static float ScorePack(GridPoint cell, GridPoint target, float distance, IReadOnlyList<GridPoint> pack)
    {
        float worstPenalty = 0f;
        float closestDistance = float.PositiveInfinity;
        float closestAlignment = 0f;
        for (int i = 0; i < pack.Count; i++)
        {
            GridPoint member = pack[i];
            float distanceToMember = cell.DistanceTo(member);
            float penalty = 36f * Math.Max(0f, 1f - distanceToMember / PackClearance);
            float packDistance = target.DistanceTo(member);
            if (packDistance > 0f)
            {
                float along = Projection(target, member, packDistance, cell);
                float alignment = along / distance;
                if (along > 0f && along <= packDistance && alignment > 0.7f)
                    penalty += 28f * alignment;

                if (packDistance < closestDistance)
                {
                    closestDistance = packDistance;
                    closestAlignment = alignment;
                }
                else if (packDistance == closestDistance)
                {
                    closestAlignment = Math.Max(closestAlignment, alignment);
                }
            }
            worstPenalty = Math.Max(worstPenalty, penalty);
        }

        return -worstPenalty - 6f * closestAlignment;
    }

    private static float ScoreFriendlyFire(GridPoint cell, GridPoint target, float distanceToTarget,
        IReadOnlyList<GridPoint> shooters)
    {
        float score = 0f;
        for (int i = 0; i < shooters.Count; i++)
        {
            GridPoint shooter = shooters[i];
            float distanceSquared = shooter.DistanceSquaredTo(cell);
            if (distanceSquared <= FriendlyFireRadius * FriendlyFireRadius)
            {
                score += 3f;
                continue;
            }

            if (!HasSafeShotSpacing(cell, shooter, target, distanceSquared, distanceToTarget))
            {
                score -= 32f;
            }
        }

        return score;
    }

    private static float ScoreMeleeBlockers(GridPoint cell, GridPoint target, float distanceToTarget,
        IReadOnlyList<GridPoint>? blockers)
    {
        if (blockers == null)
            return 0f;

        for (int i = 0; i < blockers.Count; i++)
        {
            GridPoint blocker = blockers[i];
            float separationSquared = cell.DistanceSquaredTo(blocker);
            if (separationSquared > FriendlyFireRadius * FriendlyFireRadius
                && IsInShotLine(cell, target, distanceToTarget, blocker, separationSquared, FriendlyFireRadius))
                return -64f;
        }
        return 0f;
    }

    internal static bool HasSafeShotSpacing(GridPoint cell, GridPoint shooter, GridPoint target) =>
        HasSafeShotSpacing(cell, shooter, target, cell.DistanceSquaredTo(shooter), cell.DistanceTo(target));

    private static bool HasSafeShotSpacing(GridPoint cell, GridPoint shooter, GridPoint target,
        float separationSquared, float distanceToTarget) =>
        separationSquared <= FriendlyFireRadius * FriendlyFireRadius
        || (!IsInShotLine(shooter, target, shooter.DistanceTo(target), cell, separationSquared)
            && !IsInShotLine(cell, target, distanceToTarget, shooter, separationSquared));

    private static bool IsInShotLine(GridPoint origin, GridPoint target, float shotLength, GridPoint ally,
        float distanceSquared, float minimumAlong = 0f)
    {
        if (shotLength == 0f)
            return false;

        float along = Projection(origin, target, shotLength, ally);
        return along > minimumAlong && along < shotLength - 0.5f && distanceSquared - along * along < 0.85f;
    }

    private static float Projection(GridPoint origin, GridPoint endpoint, float length, GridPoint cell) =>
        (((float)endpoint.X - origin.X) * ((float)cell.X - origin.X)
        + ((float)endpoint.Z - origin.Z) * ((float)cell.Z - origin.Z)) / length;
}
