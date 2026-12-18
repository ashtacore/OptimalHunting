using UnityEngine;
using Verse;

namespace OptimalHunting;

public sealed class OptimalHuntingMod : Mod
{
    public static OptimalHuntingSettings? Settings { get; private set; }

    public OptimalHuntingMod(ModContentPack content) : base(content)
    {
        Settings = GetSettings<OptimalHuntingSettings>();
    }

    public override string SettingsCategory() => "OptimalHunting";

    public override void DoSettingsWindowContents(Rect inRect) => Settings?.DoWindowContents(inRect);
}
