using System;
using OptimalHunting.Domain;

internal static class TacticalPositionScorerTests
{
    private static readonly HuntingConfig NeutralConfig = new()
    {
        EnableMapEdgeHerding = false,
        EnablePackAvoidance = false
    };

    public static void Run()
    {
        DocilePreyPrefersConfiguredCloseRange();
        DocilePreyWithDeathHazardRequiresStandoff();
        RetaliatoryPreyPrefersStandoffAndCover();
        EdgeHerdingPrefersApproachingFromTheBoundary();
        PackAvoidancePrefersTheClearFlank();
        ShootersKeepNearbyAlliesOutOfTheShotLine();
        ShootersAvoidAimingThroughAllies();
        ShootersChooseAClearFlankAroundMeleeBlockers();
        InvalidCellsAreRejectedAndTiesAreDeterministic();
    }

    private static TacticalPositionContext Context(GridPoint target, float retaliation = 0f) =>
        new(target, target, 101, 101, 20f, 0f, false, retaliation,
            Array.Empty<GridPoint>(), Array.Empty<GridPoint>());

    private static TacticalCellCandidate Cell(int x, int z) => new(new GridPoint(x, z), 0f, true, true);

    private static void DocilePreyPrefersConfiguredCloseRange()
    {
        TacticalPositionContext context = Context(new GridPoint(50, 50));
        HuntingConfig config = NeutralConfig with { CloseInDocileRange = 6f };
        ExpectPreference(Cell(56, 50), Cell(70, 50), context, config, "Docile prey favors close range over maximum range");
        ExpectPreference(Cell(56, 50), Cell(52, 50), context, config, "Docile prey favors the configured distance");
    }

    private static void RetaliatoryPreyPrefersStandoffAndCover()
    {
        TacticalPositionContext context = Context(new GridPoint(50, 50), retaliation: 0.2f);
        ExpectPreference(Cell(66, 50), Cell(54, 50), context, NeutralConfig, "Standoff beats lunge range");
        ExpectPreference(Cell(66, 50) with { CoverScore = 0.6f }, Cell(34, 50), context, NeutralConfig,
            "Cover improves a standoff position");
    }

    private static void DocilePreyWithDeathHazardRequiresStandoff()
    {
        TacticalPositionContext context = Context(new GridPoint(50, 50)) with { MinimumSafeDistance = 6.5f };
        HuntingConfig config = NeutralConfig with { CloseInDocileRange = 4f };
        TacticalCellCandidate[] unsafeCells = { Cell(54, 50), Cell(56, 50) };
        Check(!TacticalPositionScorer.TrySelectBestPosition(unsafeCells, context, config, out _),
            "A docile target's death hazard rules out every cell inside the standoff distance");

        TacticalCellCandidate[] candidates = { unsafeCells[0], unsafeCells[1], Cell(57, 50) };
        Check(TacticalPositionScorer.TrySelectBestPosition(candidates, context, config, out GridPoint best)
            && best == new GridPoint(57, 50), "A safe firing position beats closing in on docile prey");
        Check(!TacticalPositionScorer.TrySelectBestPosition(candidates, context with { WeaponRange = 6f }, config, out _),
            "A weapon that cannot reach from the safe standoff has no tactical firing position");
    }

    private static void EdgeHerdingPrefersApproachingFromTheBoundary()
    {
        TacticalPositionContext context = Context(new GridPoint(6, 50));
        TacticalCellCandidate outside = Cell(2, 50);
        TacticalCellCandidate inside = Cell(10, 50);
        HuntingConfig config = NeutralConfig with { EnableMapEdgeHerding = true };
        ExpectPreference(outside, inside, context, config, "Hunters approach from the nearest boundary");
        ExpectTie(outside, inside, context, NeutralConfig, "Disabling herding removes the edge preference");

        TacticalPositionContext corner = Context(new GridPoint(4, 5));
        ExpectPreference(Cell(1, 2), Cell(1, 8), corner, config, "Herding accounts for both edges near a corner");
    }

    private static void PackAvoidancePrefersTheClearFlank()
    {
        TacticalPositionContext context = Context(new GridPoint(50, 50), retaliation: 0.2f) with
        {
            NearbyPackPositions = new[] { new GridPoint(71, 50) }
        };
        TacticalCellCandidate clearFlank = Cell(34, 50);
        TacticalCellCandidate between = Cell(66, 50);
        HuntingConfig config = NeutralConfig with { EnablePackAvoidance = true };
        ExpectPreference(clearFlank, between, context, config, "Hunters avoid standing between the target and its pack");
        ExpectTie(clearFlank, between, context, NeutralConfig, "Disabling pack avoidance removes the pack penalty");
    }

    private static void ShootersKeepNearbyAlliesOutOfTheShotLine()
    {
        TacticalPositionContext context = Context(new GridPoint(50, 50), retaliation: 0.2f) with
        {
            FriendlyShooterPositions = new[] { new GridPoint(40, 50) }
        };
        ExpectPreference(Cell(35, 50), Cell(46, 50), context, NeutralConfig,
            "Staying within five tiles of a shooter beats standing farther downrange");
        ExpectPreference(Cell(50, 54), Cell(46, 50), context, NeutralConfig,
            "A clear flank beats standing beyond five tiles in the shot line");
    }

    private static void ShootersAvoidAimingThroughAllies()
    {
        TacticalPositionContext context = Context(new GridPoint(50, 50), retaliation: 0.2f) with
        {
            FriendlyShooterPositions = new[] { new GridPoint(40, 50) }
        };
        ExpectPreference(Cell(50, 66), Cell(34, 50), context, NeutralConfig,
            "An equally distant clear flank beats shooting through an ally six tiles downrange");
    }

    private static void ShootersChooseAClearFlankAroundMeleeBlockers()
    {
        GridPoint blocked = new(34, 50);
        GridPoint clearFlank = new(50, 66);
        TacticalPositionContext context = Context(new GridPoint(50, 50), retaliation: 0.2f) with
        {
            HunterPos = blocked,
            FriendlyMeleePositions = new[] { new GridPoint(49, 50) }
        };
        TacticalCellCandidate[] candidates = { Cell(blocked.X, blocked.Z), Cell(clearFlank.X, clearFlank.Z) };
        Check(TacticalPositionScorer.TrySelectBestPosition(candidates, context, NeutralConfig, out GridPoint best)
            && best == clearFlank, "A clear flank beats firing through a distant melee blocker");

        Check(TacticalPositionScorer.TrySelectBestPosition(candidates,
                context with { FriendlyMeleePositions = new[] { new GridPoint(39, 50) } }, NeutralConfig, out best)
            && best == blocked, "A melee ally within the five-tile safe radius does not penalize the shot");
    }

    private static void InvalidCellsAreRejectedAndTiesAreDeterministic()
    {
        TacticalPositionContext context = Context(new GridPoint(50, 50)) with { WeaponMinRange = 2f };
        TacticalCellCandidate[] invalid =
        {
            Cell(54, 50) with { IsStandableAndReachable = false },
            Cell(54, 50) with { HasLineOfSight = false },
            Cell(71, 50),
            Cell(51, 50)
        };
        foreach (TacticalCellCandidate candidate in invalid)
        {
            Check(float.IsNegativeInfinity(TacticalPositionScorer.ScoreCell(candidate, context, NeutralConfig)),
                $"Reject invalid position {candidate}");
        }
        Check(!TacticalPositionScorer.TrySelectBestPosition(invalid, context, NeutralConfig, out _),
            "No invalid cell is selected");

        TacticalCellCandidate[] tied = { Cell(54, 50), Cell(50, 54), Cell(50, 46) };
        GridPoint expected = new(50, 46);
        Check(TacticalPositionScorer.TrySelectBestPosition(tied, context, NeutralConfig, out GridPoint best)
            && best == expected, "Equal scores break ties by X then Z");
        Array.Reverse(tied);
        Check(TacticalPositionScorer.TrySelectBestPosition(tied, context, NeutralConfig, out best)
            && best == expected, "Reversing candidates preserves the tie-break");
    }

    private static void ExpectPreference(TacticalCellCandidate preferred, TacticalCellCandidate other,
        TacticalPositionContext context, HuntingConfig config, string contract) =>
        Check(TacticalPositionScorer.ScoreCell(preferred, context, config)
            > TacticalPositionScorer.ScoreCell(other, context, config), contract);

    private static void ExpectTie(TacticalCellCandidate first, TacticalCellCandidate second,
        TacticalPositionContext context, HuntingConfig config, string contract) =>
        Check(TacticalPositionScorer.ScoreCell(first, context, config)
            == TacticalPositionScorer.ScoreCell(second, context, config), contract);

    private static void Check(bool condition, string contract)
    {
        if (!condition)
            throw new InvalidOperationException(contract);
    }
}
