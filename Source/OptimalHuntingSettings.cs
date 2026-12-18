using OptimalHunting.Domain;
using UnityEngine;
using Verse;

namespace OptimalHunting;

public sealed class OptimalHuntingSettings : ModSettings
{
    public DefaultHuntMode DefaultHuntMode = HuntingConfig.Defaults.DefaultHuntMode;
    public float TargetSuccessProbability = HuntingConfig.Defaults.TargetSuccessProbability;
    public bool AllowSafeSoloMelee = HuntingConfig.Defaults.AllowSafeSoloMelee;
    public bool AllowGroupMelee = HuntingConfig.Defaults.AllowGroupMelee;
    public float MaxMeleeExpectedDamageRatio = HuntingConfig.Defaults.MaxMeleeExpectedDamageRatio;
    public float CloseInDocileRange = HuntingConfig.Defaults.CloseInDocileRange;
    public bool EnableMapEdgeHerding = HuntingConfig.Defaults.EnableMapEdgeHerding;
    public bool EnablePackAvoidance = HuntingConfig.Defaults.EnablePackAvoidance;
    public int RallyTimeoutTicks = HuntingConfig.Defaults.RallyTimeoutTicks;
    public bool DebugLogging = HuntingConfig.Defaults.DebugLogging;

    public override void ExposeData()
    {
        base.ExposeData();
        HuntingConfig defaults = HuntingConfig.Defaults;
        Scribe_Values.Look(ref DefaultHuntMode, "defaultHuntMode", defaults.DefaultHuntMode);
        Scribe_Values.Look(ref TargetSuccessProbability, "targetSuccessProbability", defaults.TargetSuccessProbability);
        Scribe_Values.Look(ref AllowSafeSoloMelee, "allowSafeSoloMelee", defaults.AllowSafeSoloMelee);
        Scribe_Values.Look(ref AllowGroupMelee, "allowGroupMelee", defaults.AllowGroupMelee);
        Scribe_Values.Look(ref MaxMeleeExpectedDamageRatio, "maxMeleeExpectedDamageRatio", defaults.MaxMeleeExpectedDamageRatio);
        Scribe_Values.Look(ref CloseInDocileRange, "closeInDocileRange", defaults.CloseInDocileRange);
        Scribe_Values.Look(ref EnableMapEdgeHerding, "enableMapEdgeHerding", defaults.EnableMapEdgeHerding);
        Scribe_Values.Look(ref EnablePackAvoidance, "enablePackAvoidance", defaults.EnablePackAvoidance);
        Scribe_Values.Look(ref RallyTimeoutTicks, "rallyTimeoutTicks", defaults.RallyTimeoutTicks);
        Scribe_Values.Look(ref DebugLogging, "debugLogging", defaults.DebugLogging);
    }

    public HuntingConfig ToConfig() => new HuntingConfig
    {
        DefaultHuntMode = DefaultHuntMode,
        TargetSuccessProbability = TargetSuccessProbability,
        AllowSafeSoloMelee = AllowSafeSoloMelee,
        AllowGroupMelee = AllowGroupMelee,
        MaxMeleeExpectedDamageRatio = MaxMeleeExpectedDamageRatio,
        CloseInDocileRange = CloseInDocileRange,
        EnableMapEdgeHerding = EnableMapEdgeHerding,
        EnablePackAvoidance = EnablePackAvoidance,
        RallyTimeoutTicks = RallyTimeoutTicks,
        DebugLogging = DebugLogging
    }.Normalized();

    public void DoWindowContents(Rect inRect)
    {
        var listing = new Listing_Standard();
        listing.Begin(inRect);
        float threshold = HuntingConfig.NormalizeTargetSuccessProbability(TargetSuccessProbability);
        listing.Label($"Target success probability ({threshold:P0})");
        TargetSuccessProbability = listing.Slider(
            threshold, HuntingConfig.MinTargetSuccessProbability, HuntingConfig.MaxTargetSuccessProbability);
        listing.CheckboxLabeled("Debug logging", ref DebugLogging);
        listing.End();
    }
}
