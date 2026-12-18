using System;

namespace OptimalHunting.Domain;

public enum DefaultHuntMode
{
    AutoHunt,
    SoloHunt
}

public sealed record HuntingConfig
{
    internal static HuntingConfig Defaults { get; } = new();
    internal const float MinTargetSuccessProbability = 0.50f;
    internal const float MaxTargetSuccessProbability = 0.99f;

    public DefaultHuntMode DefaultHuntMode { get; init; } = DefaultHuntMode.AutoHunt;
    public float TargetSuccessProbability { get; init; } = 0.90f;
    public bool AllowSafeSoloMelee { get; init; } = true;
    public bool AllowGroupMelee { get; init; } = false;
    public float MaxMeleeExpectedDamageRatio { get; init; } = 0.15f;
    public float CloseInDocileRange { get; init; } = 4.0f;
    public bool EnableMapEdgeHerding { get; init; } = true;
    public bool EnablePackAvoidance { get; init; } = true;
    public int RallyTimeoutTicks { get; init; } = 1800;
    public bool DebugLogging { get; init; } = false;

    public HuntingConfig Normalized() => this with
    {
        DefaultHuntMode = Enum.IsDefined(typeof(DefaultHuntMode), DefaultHuntMode)
            ? DefaultHuntMode
            : DefaultHuntMode.AutoHunt,
        TargetSuccessProbability = NormalizeTargetSuccessProbability(TargetSuccessProbability),
        MaxMeleeExpectedDamageRatio = ClampFinite(
            MaxMeleeExpectedDamageRatio, Defaults.MaxMeleeExpectedDamageRatio, 0.01f, 0.50f),
        CloseInDocileRange = ClampFinite(CloseInDocileRange, Defaults.CloseInDocileRange, 1.5f, 15.0f),
        RallyTimeoutTicks = Math.Clamp(RallyTimeoutTicks, 300, 12000)
    };

    internal static float NormalizeTargetSuccessProbability(float value) =>
        ClampFinite(value, Defaults.TargetSuccessProbability, MinTargetSuccessProbability, MaxTargetSuccessProbability);

    private static float ClampFinite(float value, float defaultValue, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : defaultValue;
}
