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
            new("Cougar Solo (Melee Test)", "Cougar", 1, 1)
        ];
        var options = presets.Select(preset => new DebugMenuOption(preset.Name, DebugMenuOptionMode.Action,
            () => OpenLoadouts(preset)));
        Find.WindowStack.Add(new Dialog_DebugOptionListLister(options, "Choose an animal matchup"));
    }

    private static void OpenLoadouts(Preset preset)
    {
        Loadout[] loadouts =
        [
            new("Novice Bow", "skill 4, recurve bow, unarmored", 4, "Bow_Recurve"),
            new("Standard Rifle", "skill 10, bolt-action rifle, flak vest", 10, "Gun_BoltActionRifle",
                Armor: "Apparel_FlakVest"),
            new("Veteran Assault", "skill 15, assault rifle, recon armor", 15, "Gun_AssaultRifle",
                Armor: "Apparel_ArmorRecon", Helmet: "Apparel_ArmorHelmetRecon"),
            new("Unarmored Melee", "skill 10, steel longsword", 10, "MeleeWeapon_LongSword", Stuff: "Steel"),
            new("Armored Melee", "skill 16, plasteel longsword, marine armor", 16, "MeleeWeapon_LongSword",
                Stuff: "Plasteel", Armor: "Apparel_PowerArmor", Helmet: "Apparel_PowerArmorHelmet")
        ];
        var options = loadouts.Select(loadout => new DebugMenuOption(
            $"{loadout.Name} ({loadout.Description})", DebugMenuOptionMode.Tool, () => SpawnMatchup(preset, loadout)));
        Find.WindowStack.Add(new Dialog_DebugOptionListLister(options, "Choose a hunter loadout, then click an open area"));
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

        if (animal.Downed || HuntingOrderMapComponent.IsTargetAggroed(animal))
        {
            Reject("Cannot start calibration tracking after the animal is downed or has retaliated.");
            return;
        }

        var orders = map.GetComponent<HuntingOrderMapComponent>();
        var (prediction, hunters) = orders.PreviewCalibrationParty(animal);
        if (prediction == null || !tracker.StartTrial($"Selected: {animal.kindDef.label}", animal, hunters, prediction))
        {
            Reject("Select an animal with an active hunt order or hunting job and eligible hunters.");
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
            Reject("Could not export calibration CSV. See the log for details.");
    }

    [DebugAction(Category, "Clear calibration trials", allowedGameStates = AllowedGameStates.PlayingOnMap)]
    private static void ClearTrials()
    {
        if (!Prefs.DevMode || Find.CurrentMap is not { } map)
            return;

        map.GetComponent<CalibrationMapComponent>().ClearTrials();
        Notify("Calibration trial records and active tracking cleared.");
    }

    private static void SpawnMatchup(Preset preset, Loadout loadout)
    {
        if (!Prefs.DevMode || Find.CurrentMap is not { } map)
            return;

        var tracker = map.GetComponent<CalibrationMapComponent>();
        if (tracker.HasActiveTrial)
        {
            Reject("A calibration trial is already running.");
            return;
        }

        if (!OptimalHuntingBootstrap.HarmonyReady)
        {
            Reject("Calibration presets require the OptimalHunting Harmony patches.");
            return;
        }

        string scenarioName = $"{preset.Name} | {loadout.Name}";
        PawnKindDef animalKind = DefDatabase<PawnKindDef>.GetNamedSilentFail(preset.AnimalKind);
        ThingDef weapon = DefDatabase<ThingDef>.GetNamedSilentFail(loadout.Weapon);
        ThingDef? stuff = loadout.Stuff is { } stuffName ? DefDatabase<ThingDef>.GetNamedSilentFail(stuffName) : null;
        ThingDef? armor = loadout.Armor is { } armorName ? DefDatabase<ThingDef>.GetNamedSilentFail(armorName) : null;
        ThingDef? helmet = loadout.Helmet is { } helmetName ? DefDatabase<ThingDef>.GetNamedSilentFail(helmetName) : null;
        if (animalKind?.race?.race?.Animal != true || weapon?.IsWeapon != true || Faction.OfPlayer == null
            || (loadout.Stuff != null && stuff == null) || (loadout.Armor != null && armor == null)
            || (loadout.Helmet != null && helmet == null))
        {
            Reject($"Required pawn or equipment definitions are missing for {scenarioName}.");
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
            hunter.skills.GetSkill(weapon.IsRangedWeapon ? SkillDefOf.Shooting : SkillDefOf.Melee).Level = loadout.Skill;

            var equipment = (ThingWithComps)ThingMaker.MakeThing(weapon, stuff);
            equipment.GetComp<CompQuality>()?.SetQuality(QualityCategory.Normal, null);
            hunter.equipment.AddEquipment(equipment);
            if (armor != null)
                WearArmor(hunter, armor);
            if (helmet != null)
                WearArmor(hunter, helmet);

            hunters[i] = hunter;
            GenSpawn.Spawn(hunter, spawnCells[preset.PackSize + i], map);
        }

        var orders = map.GetComponent<HuntingOrderMapComponent>();
        if (!orders.TryStartCalibrationPriorityHunt(animals[0], hunters, out var participants, out var prediction)
            || !tracker.StartTrial(scenarioName, animals[0], participants, prediction))
        {
            orders.EndCalibrationOrder(animals[0]);
            foreach (Pawn pawn in hunters.Concat(animals))
                pawn.Destroy();

            Reject($"{scenarioName} could not start with its full squad. Check hunting eligibility, melee safety, and rally space.");
            return;
        }

        Notify($"Started {scenarioName} with {participants.Count} hunters. Predicted zero downed or killed: {prediction.ZeroDownedProbability:P1}.");
    }

    private static void WearArmor(Pawn hunter, ThingDef def)
    {
        var apparel = (Apparel)ThingMaker.MakeThing(def);
        apparel.GetComp<CompQuality>()?.SetQuality(QualityCategory.Excellent, null);
        hunter.apparel.Wear(apparel);
    }

    private static void Notify(string message) => Messages.Message(message, MessageTypeDefOf.NeutralEvent, historical: false);

    private static void Reject(string message) => Messages.Message(message, MessageTypeDefOf.RejectInput, historical: false);

    private sealed record Preset(string Name, string AnimalKind, int PackSize, int HunterCount);

    private sealed record Loadout(string Name, string Description, int Skill, string Weapon,
        string? Stuff = null, string? Armor = null, string? Helmet = null);
}
