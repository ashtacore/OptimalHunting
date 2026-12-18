using OptimalHunting.Domain;
using UnityEngine;
using Verse;

namespace OptimalHunting;

public sealed class OptimalHuntingSettings : ModSettings
{
    private Vector2 scrollPosition;
    private float contentHeight = 620f;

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

    public void ResetToDefaults()
    {
        HuntingConfig defaults = HuntingConfig.Defaults;
        DefaultHuntMode = defaults.DefaultHuntMode;
        TargetSuccessProbability = defaults.TargetSuccessProbability;
        AllowSafeSoloMelee = defaults.AllowSafeSoloMelee;
        AllowGroupMelee = defaults.AllowGroupMelee;
        MaxMeleeExpectedDamageRatio = defaults.MaxMeleeExpectedDamageRatio;
        CloseInDocileRange = defaults.CloseInDocileRange;
        EnableMapEdgeHerding = defaults.EnableMapEdgeHerding;
        EnablePackAvoidance = defaults.EnablePackAvoidance;
        RallyTimeoutTicks = defaults.RallyTimeoutTicks;
        DebugLogging = defaults.DebugLogging;
    }

    public void DoWindowContents(Rect inRect)
    {
        Color color = GUI.color;
        GameFont font = Text.Font;
        TextAnchor anchor = Text.Anchor;
        var view = new Rect(0f, 0f, Mathf.Max(1f, inRect.width - 20f), contentHeight);
        var listing = new Listing_Standard { maxOneColumn = true };
        Widgets.BeginScrollView(inRect, ref scrollPosition, view);
        try
        {
            GUI.color = Color.white;
            Text.Font = GameFont.Small;
            Text.Anchor = TextAnchor.UpperLeft;
            listing.Begin(view);
            try
            {
                DrawSettings(listing, ToConfig());
                contentHeight = listing.CurHeight;
            }
            finally
            {
                listing.End();
            }
        }
        finally
        {
            Widgets.EndScrollView();
            GUI.color = color;
            Text.Font = font;
            Text.Anchor = anchor;
        }
    }

    private void DrawSettings(Listing_Standard listing, HuntingConfig config)
    {
        DrawSection(listing, "Risk & Defaults");
        listing.Label($"Target zero-downed probability ({config.TargetSuccessProbability:P0})");
        TargetSuccessProbability = listing.Slider(config.TargetSuccessProbability,
            HuntingConfig.MinTargetSuccessProbability, HuntingConfig.MaxTargetSuccessProbability);
        listing.Label("Default hunt mode for Wildlife and Orders → Hunt");
        if (listing.RadioButton("Auto Hunt", config.DefaultHuntMode == DefaultHuntMode.AutoHunt))
            DefaultHuntMode = DefaultHuntMode.AutoHunt;
        if (listing.RadioButton("Solo Hunt", config.DefaultHuntMode == DefaultHuntMode.SoloHunt))
            DefaultHuntMode = DefaultHuntMode.SoloHunt;

        listing.GapLine();
        DrawSection(listing, "Melee Hunters");
        listing.CheckboxLabeled("Allow safe solo melee hunts", ref AllowSafeSoloMelee);
        listing.CheckboxLabeled("Allow melee hunters in hunting groups", ref AllowGroupMelee);
        listing.Label($"Max melee expected damage ratio ({config.MaxMeleeExpectedDamageRatio:P0})");
        MaxMeleeExpectedDamageRatio = listing.Slider(config.MaxMeleeExpectedDamageRatio, 0.01f, 0.50f);

        listing.GapLine();
        DrawSection(listing, "Smarter AI & Rally");
        listing.Label($"Close-in range for docile prey ({config.CloseInDocileRange:F1} tiles)");
        CloseInDocileRange = listing.Slider(config.CloseInDocileRange, 1.5f, 15f);
        listing.CheckboxLabeled("Enable map-edge herding", ref EnableMapEdgeHerding);
        listing.CheckboxLabeled("Enable pack-avoidance positioning", ref EnablePackAvoidance);
        listing.Label($"Party rally timeout ({config.RallyTimeoutTicks / (float)GenTicks.TicksPerRealSecond:F1} seconds)");
        RallyTimeoutTicks = Mathf.RoundToInt(listing.Slider(config.RallyTimeoutTicks, 300f, 12000f));

        listing.GapLine();
        DrawSection(listing, "Diagnostics & Reset");
        listing.CheckboxLabeled("Debug logging", ref DebugLogging);
        if (listing.ButtonText("Reset to defaults"))
            ResetToDefaults();
    }

    private static void DrawSection(Listing_Standard listing, string title)
    {
        Text.Font = GameFont.Medium;
        listing.Label(title);
        Text.Font = GameFont.Small;
    }
}
