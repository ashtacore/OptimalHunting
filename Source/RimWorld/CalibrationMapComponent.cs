using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OptimalHunting.Domain;
using RimWorld.Planet;
using Verse;

namespace OptimalHunting;

public sealed class CalibrationMapComponent : MapComponent
{
    private const int TimeoutTicks = 12000;
    private readonly List<CalibrationTrialRecord> trials = new();
    private ActiveTrial? activeTrial;

    public CalibrationMapComponent(Map map) : base(map) { }

    internal bool HasActiveTrial => activeTrial != null;

    public bool StartTrial(string scenarioName, Pawn targetAnimal, IReadOnlyList<Pawn> participatingHunters,
        HuntRiskEstimate prediction)
    {
        if (!Prefs.DevMode || activeTrial != null || participatingHunters.Count == 0
            || !CombatSnapshotMapper.IsHuntableAnimal(targetAnimal, map))
            return false;

        int packSize = 1 + map.listerThings.ThingsOfDef(targetAnimal.def)
            .Count(thing => thing is Pawn member && CombatSnapshotMapper.IsNearbyPackMember(member, targetAnimal, map));
        activeTrial = new ActiveTrial(scenarioName, targetAnimal, participatingHunters.Distinct().ToArray(),
            prediction, packSize, Find.TickManager.TicksGame);
        return true;
    }

    public override void MapComponentTick()
    {
        if (!Prefs.DevMode || activeTrial is not { } trial)
            return;

        int incapacitated = 0;
        for (int i = 0; i < trial.Hunters.Length; i++)
        {
            Pawn hunter = trial.Hunters[i];
            trial.Killed[i] |= hunter.Dead;
            trial.Downed[i] |= hunter.Downed;
            if (hunter.Dead || hunter.Downed)
                incapacitated++;

            float damage = hunter.Dead ? 1f : 1f - hunter.health.summaryHealth.SummaryHealthPercent;
            trial.PeakDamage = Math.Max(trial.PeakDamage, damage);
        }

        int elapsed = Find.TickManager.TicksGame - trial.StartTick;
        Pawn target = trial.Animal;
        bool leftMap = !target.Spawned || target.Map != map;
        if (!target.Dead && !leftMap && incapacitated < trial.Hunters.Length && elapsed < TimeoutTicks)
            return;

        // A living pawn transferred to the world from the map edge has escaped.
        bool escaped = !target.Dead && leftMap && target.IsWorldPawn()
            && target.Position.IsValid && target.Position.CloseToEdge(map, 1);
        var record = new CalibrationTrialRecord(trial.Name, target.kindDef.defName, trial.PackSize,
            trial.Hunters.Length, trial.Prediction.ZeroDownedProbability, trial.Prediction.ExpectedRetaliationProbability,
            trial.Downed.Count(downed => downed), trial.Killed.Count(killed => killed), trial.PeakDamage, escaped, elapsed);
        trials.Add(record);
        activeTrial = null;

        string reason = target.Dead ? "prey killed" : escaped ? "prey escaped off map" : leftMap ? "prey despawned"
            : incapacitated == trial.Hunters.Length ? "all hunters incapacitated" : "trial timed out";
        Log.Message($"[OptimalHunting] Calibration {trial.Name} ended after {elapsed} ticks ({reason}). " +
            $"Predicted zero downed or killed: {record.PredictedZeroDownedProbability:P1}. " +
            $"Downed: {record.ColonistsDowned}. Killed: {record.ColonistsKilled}. Peak damage: {record.MaxHunterDamageRatio:P1}.");
    }

    public bool ExportCsv(out string outputPath)
    {
        outputPath = Path.Combine(GenFilePaths.ConfigFolderPath, "OptimalHunting_Calibration.csv");
        if (!Prefs.DevMode)
            return false;

        try
        {
            File.WriteAllText(outputPath, CalibrationAnalyzer.FormatCsv(trials));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[OptimalHunting] Could not export calibration CSV to {outputPath}. {exception.Message}");
            return false;
        }
    }

    public string GetSummaryReport() => CalibrationAnalyzer.FormatSummaryReport(trials);

    public void ClearTrials()
    {
        activeTrial = null;
        trials.Clear();
    }

    public override void ExposeData()
    {
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
            ClearTrials();
    }

    private sealed class ActiveTrial(string name, Pawn animal, Pawn[] hunters, HuntRiskEstimate prediction,
        int packSize, int startTick)
    {
        public string Name { get; } = name;
        public Pawn Animal { get; } = animal;
        public Pawn[] Hunters { get; } = hunters;
        public HuntRiskEstimate Prediction { get; } = prediction;
        public int PackSize { get; } = packSize;
        public int StartTick { get; } = startTick;
        public bool[] Downed { get; } = new bool[hunters.Length];
        public bool[] Killed { get; } = new bool[hunters.Length];
        public float PeakDamage { get; set; }
    }
}
