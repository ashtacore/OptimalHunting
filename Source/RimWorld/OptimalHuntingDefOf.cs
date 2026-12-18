using RimWorld;
using Verse;

namespace OptimalHunting.RimWorldIntegration;

[DefOf]
public static class OptimalHuntingDefOf
{
    public static JobDef OptimalHunting_GroupHunt = null!;

    static OptimalHuntingDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(OptimalHuntingDefOf));
}
