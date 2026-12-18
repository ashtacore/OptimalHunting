using System;
using OptimalHunting.Domain;

ClampsOutOfRangeValues();
ReplacesNonFiniteValuesWithDefaults();
PreservesValidOverrides();
LeavesOriginalConfigUnchanged();
NormalizesUndefinedHuntMode();
HuntRiskEvaluatorTests.Run();
CalibrationAnalyticsTests.Run();
HuntingPartySelectorTests.Run();
HuntOrderRegistryTests.Run();
TacticalPositionScorerTests.Run();
HuntingPartyCoordinatorTests.Run();
Console.WriteLine("All hunting domain tests passed.");

static void NormalizesUndefinedHuntMode()
{
    var defaults = new HuntingConfig();
    var input = defaults with { DefaultHuntMode = (DefaultHuntMode)123 };
    AssertEqual(defaults, input.Normalized(), "Undefined hunt modes fall back to Auto Hunt");
}

static void ClampsOutOfRangeValues()
{
    var belowMinimum = new HuntingConfig
    {
        TargetSuccessProbability = 0.10f,
        MaxMeleeExpectedDamageRatio = -0.10f,
        CloseInDocileRange = 0f,
        RallyTimeoutTicks = 0
    };
    var aboveMaximum = new HuntingConfig
    {
        TargetSuccessProbability = 1.0f,
        MaxMeleeExpectedDamageRatio = 0.75f,
        CloseInDocileRange = 30.0f,
        RallyTimeoutTicks = 24000
    };

    AssertEqual(belowMinimum with
    {
        TargetSuccessProbability = 0.50f,
        MaxMeleeExpectedDamageRatio = 0.01f,
        CloseInDocileRange = 1.5f,
        RallyTimeoutTicks = 300
    }, belowMinimum.Normalized(), "Clamp values below their minimums");
    AssertEqual(aboveMaximum with
    {
        TargetSuccessProbability = 0.99f,
        MaxMeleeExpectedDamageRatio = 0.50f,
        CloseInDocileRange = 15.0f,
        RallyTimeoutTicks = 12000
    }, aboveMaximum.Normalized(), "Clamp values above their maximums");
}

static void ReplacesNonFiniteValuesWithDefaults()
{
    var expected = new HuntingConfig
    {
        TargetSuccessProbability = 0.90f,
        MaxMeleeExpectedDamageRatio = 0.15f,
        CloseInDocileRange = 4.0f,
        RallyTimeoutTicks = 2400
    };
    foreach (float nonFinite in new[] { float.NaN, float.PositiveInfinity, float.NegativeInfinity })
    {
        var input = expected with
        {
            TargetSuccessProbability = nonFinite,
            MaxMeleeExpectedDamageRatio = nonFinite,
            CloseInDocileRange = nonFinite
        };
        AssertEqual(expected, input.Normalized(), $"Restore float defaults for {nonFinite}");
    }
}

static void PreservesValidOverrides()
{
    var custom = new HuntingConfig
    {
        DefaultHuntMode = DefaultHuntMode.SoloHunt,
        TargetSuccessProbability = 0.82f,
        AllowSafeSoloMelee = false,
        AllowGroupMelee = true,
        MaxMeleeExpectedDamageRatio = 0.20f,
        CloseInDocileRange = 6.0f,
        EnableMapEdgeHerding = false,
        EnablePackAvoidance = false,
        RallyTimeoutTicks = 3600,
        DebugLogging = true
    };

    AssertEqual(custom with { }, custom.Normalized(), "Preserve all valid custom settings");
}

static void LeavesOriginalConfigUnchanged()
{
    var original = new HuntingConfig
    {
        TargetSuccessProbability = float.NaN,
        MaxMeleeExpectedDamageRatio = 0.8f,
        CloseInDocileRange = 0.5f,
        RallyTimeoutTicks = 100
    };
    HuntingConfig snapshot = original with { };

    _ = original.Normalized();

    AssertEqual(snapshot, original, "Leave the input record unchanged");
}

static void AssertEqual(HuntingConfig expected, HuntingConfig actual, string contract)
{
    if (expected != actual)
    {
        throw new InvalidOperationException($"{contract}. Expected {expected}, got {actual}.");
    }
}
