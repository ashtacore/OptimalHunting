using System;

namespace OptimalHunting.Domain;

public sealed record RiskModelTuning
{
    public static RiskModelTuning Default { get; } = new();

    public float PackRevengeProbabilityPerNearbyMember { get; init; } = 0.50f;
    public float DownedDamageRatioThreshold { get; init; } = 0.65f;
    public float DamageVarianceFactor { get; init; } = 0.35f;
    public float MeleeExposureMultiplier { get; init; } = 1.35f;
    public float RangedKiteGraceSeconds { get; init; } = 0.75f;
    public float MinimumArmorDamageMultiplier { get; init; } = 0.10f;

    public RiskModelTuning Normalized() => this with
    {
        PackRevengeProbabilityPerNearbyMember = ClampFinite(
            PackRevengeProbabilityPerNearbyMember, Default.PackRevengeProbabilityPerNearbyMember, 0f, 1f),
        DownedDamageRatioThreshold = ClampFinite(
            DownedDamageRatioThreshold, Default.DownedDamageRatioThreshold, 0.01f, 1f),
        DamageVarianceFactor = ClampFinite(DamageVarianceFactor, Default.DamageVarianceFactor, 0f, 1f),
        MeleeExposureMultiplier = ClampFinite(
            MeleeExposureMultiplier, Default.MeleeExposureMultiplier, 1f, float.MaxValue),
        RangedKiteGraceSeconds = ClampFinite(RangedKiteGraceSeconds, Default.RangedKiteGraceSeconds, 0f, float.MaxValue),
        MinimumArmorDamageMultiplier = ClampFinite(
            MinimumArmorDamageMultiplier, Default.MinimumArmorDamageMultiplier, 0f, 1f)
    };

    private static float ClampFinite(float value, float fallback, float min, float max) =>
        float.IsFinite(value) ? Math.Clamp(value, min, max) : fallback;
}
