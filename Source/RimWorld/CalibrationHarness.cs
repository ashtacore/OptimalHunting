using System.Collections.Generic;
using System.Linq;
using LudeonTK;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalHunting;

internal static class CalibrationHarness
{
    private const string Category = "OptimalHunting";

    [DebugAction(Category, "Spawn calibration matchup...", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    private static void OpenMatchups()
    {
        if (!Prefs.DevMode)
            return;

        Preset[] presets =
        [
            new("Deer Solo", "Deer", 1, 1),
            new("Muffalo Solo", "Muffalo", 1, 1),
            new("Muffalo Pack (4)", "Muffalo", 4, 4),
            new("Grizzly Bear Solo", "Bear_Grizzly", 1, 1),
            new("Elephant Pack (3)", "Elephant", 3, 6),
            new("Thrumbo Solo", "Thrumbo", 1, 6),
            new("Cougar vs Armored Melee", "Cougar", 1, 1, Melee: true, Armored: true),
            new("Cougar vs Unarmored Melee", "Cougar", 1, 1, Melee: true)
        ];
        var options = presets.Select(preset => new DebugMenuOption(preset.Name, DebugMenuOptionMode.Tool,
            () => SpawnMatchup(preset)));
        Find.WindowStack.Add(new Dialog_DebugOptionListLister(options, "Choose a matchup, then click an open area"));
    }

    [DebugAction(Category, "Track trial on selected animal", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    private static void TrackSelectedAnimal()
    {
        if (!Prefs.DevMode || Find.CurrentMap is not { } map)
            return;

        var tracker = map.GetComponent<CalibrationMapComponent>();
        if (tracker.HasActiveTrial)
        {
            Reject("A calibration trial is already running.");
            return;
        }

        if (Find.Selector.SingleSelectedThing is not Pawn animal || !CombatSnapshotMapper.IsHuntableAnimal(animal, map))
        {
            Reject("Select one wild animal to track a calibration trial.");
            return;
        }

        var (selection, hunters) = map.GetComponent<HuntingOrderMapComponent>().PreviewCalibrationParty(animal);
        if (!tracker.StartTrial($"Selected: {animal.kindDef.label}", animal, hunters, selection.RiskEstimate))
        {
            Reject("No eligible hunters were predicted for this animal.");
            return;
        }

        Notify($"Tracking {hunters.Count} predicted hunters. This debug action observes the hunt without issuing an order.");
    }

    [DebugAction(Category, "Log calibration summary", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    private static void LogSummary()
    {
        if (!Prefs.DevMode || Find.CurrentMap is not { } map)
            return;

        Log.Message(map.GetComponent<CalibrationMapComponent>().GetSummaryReport());
        Notify("OptimalHunting calibration summary written to the log.");
    }

    [DebugAction(Category, "Export calibration CSV", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    private static void ExportCsv()
    {
        if (!Prefs.DevMode || Find.CurrentMap is not { } map)
            return;

        if (map.GetComponent<CalibrationMapComponent>().ExportCsv(out string path))
            Notify($"Calibration CSV exported to {path}");
        else
            Reject($"Could not export calibration CSV to {path}. See the log for details.");
    }

    [DebugAction(Category, "Clear calibration trials", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    private static void ClearTrials()
    {
        if (!Prefs.DevMode || Find.CurrentMap is not { } map)
            return;

        map.GetComponent<CalibrationMapComponent>().ClearTrials();
        Notify("Calibration trial records and active tracking cleared.");
    }

    private static void SpawnMatchup(Preset preset)
    {
        if (!Prefs.DevMode || Find.CurrentMap is not { } map)
            return;

        var tracker = map.GetComponent<CalibrationMapComponent>();
        if (tracker.HasActiveTrial)
        {
            Reject("A calibration trial is already running.");
            return;
        }

        PawnKindDef animalKind = DefDatabase<PawnKindDef>.GetNamedSilentFail(preset.AnimalKind);
        ThingDef weapon = DefDatabase<ThingDef>.GetNamedSilentFail(preset.Melee ? "MeleeWeapon_LongSword" : "Gun_BoltActionRifle");
        ThingDef? stuff = preset.Melee ? DefDatabase<ThingDef>.GetNamedSilentFail("Plasteel") : null;
        ThingDef? armor = preset.Armored ? DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_PowerArmor") : null;
        ThingDef? helmet = preset.Armored ? DefDatabase<ThingDef>.GetNamedSilentFail("Apparel_PowerArmorHelmet") : null;
        if (animalKind?.race?.race?.Animal != true || weapon?.IsWeapon != true || Faction.OfPlayer == null
            || (preset.Melee && stuff == null) || (preset.Armored && (armor == null || helmet == null)))
        {
            Reject($"Required pawn or equipment definitions are missing for {preset.Name}.");
            return;
        }

        IntVec3 center = UI.MouseCell();
        var cells = new HashSet<IntVec3>();
        var spawnCells = new IntVec3[preset.PackSize + preset.HunterCount];
        if (!center.InBounds(map) || !center.Standable(map))
        {
            Reject("Click a standable map cell to spawn this matchup.");
            return;
        }

        for (int i = 0; i < spawnCells.Length; i++)
        {
            bool forHunter = i >= preset.PackSize;
            int radius = forHunter ? 20 : 4;
            if (!CellFinder.TryFindRandomCellNear(center, map, radius,
                cell => !cell.CloseToEdge(map, 1) && cell.Standable(map) && cell.GetThingList(map).Count == 0
                    && !cells.Contains(cell) && (!forHunter || cell.DistanceToSquared(center) >= 64)
                    && map.reachability.CanReach(center, cell, PathEndMode.OnCell,
                        TraverseMode.NoPassClosedDoors, Danger.Deadly),
                out spawnCells[i], maxTries: 300))
            {
                Reject("Choose an open area with room for the prey and hunters.");
                return;
            }

            cells.Add(spawnCells[i]);
        }

        var animals = new Pawn[preset.PackSize];
        for (int i = 0; i < animals.Length; i++)
        {
            animals[i] = PawnGenerator.GeneratePawn(new PawnGenerationRequest(animalKind,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            GenSpawn.Spawn(animals[i], spawnCells[i], map);
        }

        var hunters = new Pawn[preset.HunterCount];
        for (int i = 0; i < hunters.Length; i++)
        {
            Pawn hunter = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist,
                faction: Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                mustBeCapableOfViolence: true, forceNoGear: true, forceBaselinerChance: 1f,
                validatorPostGear: CombatSnapshotMapper.HasHuntingWorkEnabled));
            hunter.skills.GetSkill(SkillDefOf.Shooting).Level = 12;
            hunter.skills.GetSkill(SkillDefOf.Melee).Level = 16;

            var equipment = (ThingWithComps)ThingMaker.MakeThing(weapon, stuff);
            equipment.GetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, null);
            hunter.equipment.AddEquipment(equipment);
            if (armor != null && helmet != null)
            {
                WearArmor(hunter, armor);
                WearArmor(hunter, helmet);
            }

            hunters[i] = hunter;
            GenSpawn.Spawn(hunter, spawnCells[preset.PackSize + i], map);
        }

        var orders = map.GetComponent<HuntingOrderMapComponent>();
        if (!orders.TryStartCalibrationPriorityHunt(animals[0], hunters, out var participants, out var prediction)
            || !tracker.StartTrial(preset.Name, animals[0], participants, prediction))
        {
            orders.CancelOrder(animals[0]);
            foreach (Pawn pawn in hunters.Concat(animals))
                pawn.Destroy();

            Reject($"{preset.Name} could not start with its full squad. Check hunting eligibility, melee safety, and rally space.");
            return;
        }

        Notify($"Started {preset.Name} with {participants.Count} hunters. Predicted zero downed or killed: {prediction.ZeroDownedProbability:P1}.");
    }

    private static void WearArmor(Pawn hunter, ThingDef def)
    {
        var apparel = (Apparel)ThingMaker.MakeThing(def);
        apparel.GetComp<CompQuality>()?.SetQuality(QualityCategory.Excellent, null);
        hunter.apparel.Wear(apparel);
    }

    private static void Notify(string message) => Messages.Message(message, MessageTypeDefOf.NeutralEvent, historical: false);

    private static void Reject(string message) => Messages.Message(message, MessageTypeDefOf.RejectInput, historical: false);

    private sealed record Preset(string Name, string AnimalKind, int PackSize, int HunterCount,
        bool Melee = false, bool Armored = false);
}
