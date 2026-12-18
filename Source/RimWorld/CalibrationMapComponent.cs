using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OptimalHunting.Domain;
using RimWorld;
using Verse;

namespace OptimalHunting;

public sealed class CalibrationMapComponent : MapComponent
{
    private const int TimeoutTicks = 12000;
    private List<CalibrationTrialRecord>? trials;
    private ActiveTrial? activeTrial;

    public CalibrationMapComponent(Map map) : base(map) { }

    internal bool HasActiveTrial => activeTrial != null;

    public bool StartTrial(string scenarioName, Pawn targetAnimal, IReadOnlyList<Pawn> participatingHunters,
        HuntRiskEstimate prediction)
    {
        if (!Prefs.DevMode || activeTrial != null || participatingHunters.Count == 0
            || !CombatSnapshotMapper.IsHuntableAnimal(targetAnimal, map)
            || targetAnimal.Downed
            || HuntingOrderMapComponent.IsTargetAggroed(targetAnimal))
            return false;

        var orders = map.GetComponent<HuntingOrderMapComponent>();
        bool huntStarted = participatingHunters.Any(hunter => HuntingOrderMapComponent.IsWorkingHunt(hunter, targetAnimal));
        if (!huntStarted && !orders.HasHuntOrder(targetAnimal))
            return false;

        int packSize = 1;
        foreach (Thing thing in map.listerThings.ThingsOfDef(targetAnimal.def))
        {
            if (thing is Pawn member && CombatSnapshotMapper.IsNearbyPackMember(member, targetAnimal, map))
                packSize++;
        }

        activeTrial = new ActiveTrial(scenarioName, targetAnimal, participatingHunters.Distinct().ToArray(),
            prediction, packSize, Find.TickManager.TicksGame, orders.OwnsCalibrationOrder(targetAnimal))
        {
            HuntStarted = huntStarted
        };
        return true;
    }

    public override void MapComponentUpdate()
    {
        if (activeTrial is { } trial && !Prefs.DevMode)
            FinishTrial(trial, CalibrationTrialOutcome.Interrupted, Find.TickManager.TicksGame - trial.StartTick);
    }

    public override void MapComponentTick()
    {
        if (activeTrial is not { } trial)
            return;

        int elapsed = Find.TickManager.TicksGame - trial.StartTick;
        if (!Prefs.DevMode)
        {
            FinishTrial(trial, CalibrationTrialOutcome.Interrupted, elapsed);
            return;
        }

        int incapacitated = 0;
        bool hunterLeftMap = false;
        bool huntingNow = false;
        for (int i = 0; i < trial.Hunters.Length; i++)
        {
            Pawn hunter = trial.Hunters[i];
            trial.Killed[i] |= hunter.Dead;
            trial.Downed[i] |= hunter.Downed;
            if (hunter.Dead || hunter.Downed)
                incapacitated++;
            else if (hunter.Map != map)
                hunterLeftMap = true;
            huntingNow |= HuntingOrderMapComponent.IsWorkingHunt(hunter, trial.Animal);

            float damage = hunter.Dead ? 1f : 1f - hunter.health.summaryHealth.SummaryHealthPercent;
            trial.PeakDamage = Math.Max(trial.PeakDamage, damage);
        }

        Pawn target = trial.Animal;
        foreach (Pawn colonist in map.mapPawns.FreeColonistsSpawned)
        {
            if (HuntingOrderMapComponent.IsWorkingHunt(colonist, target) && Array.IndexOf(trial.Hunters, colonist) < 0)
            {
                FinishTrial(trial, CalibrationTrialOutcome.Interrupted, elapsed);
                return;
            }
        }

        trial.HuntStarted |= huntingNow;
        if (target.Dead)
            trial.PrimaryKillTicks ??= elapsed;

        bool leftMap = !target.Spawned || target.Map != map;
        bool packStillFighting = HasActiveRevengeParticipants(trial);
        var orders = map.GetComponent<HuntingOrderMapComponent>();
        bool orderLost = !orders.HasHuntOrder(target);
        CalibrationTrialOutcome? outcome = null;
        if (!trial.HuntStarted)
        {
            if (target.Dead || leftMap || orderLost || hunterLeftMap
                || incapacitated == trial.Hunters.Length || elapsed >= TimeoutTicks)
                outcome = CalibrationTrialOutcome.Unstarted;
        }
        else if (!target.Dead && leftMap && !trial.Escaped)
            outcome = CalibrationTrialOutcome.DespawnedOther;
        else if (incapacitated == trial.Hunters.Length)
            outcome = CalibrationTrialOutcome.Completed;
        else if (hunterLeftMap || (!target.Dead && !leftMap
            && (trial.OwnsOrder ? orderLost || !orders.OwnsCalibrationOrder(target) : orderLost && !huntingNow)))
            outcome = CalibrationTrialOutcome.Interrupted;
        else
        {
            if (!packStillFighting && (target.Dead || trial.Escaped))
                outcome = target.Dead ? CalibrationTrialOutcome.Completed : CalibrationTrialOutcome.EscapedOffMap;
            else if (elapsed >= TimeoutTicks)
                outcome = CalibrationTrialOutcome.TimedOut;
        }

        if (outcome is { } terminalOutcome)
            FinishTrial(trial, terminalOutcome, elapsed);
    }

    private bool HasActiveRevengeParticipants(ActiveTrial trial)
    {
        List<Pawn> participants = trial.PackMembers;
        for (int i = participants.Count - 1; i >= 0; i--)
        {
            Pawn member = participants[i];
            if (!member.Spawned || member.Map != map || member.Dead || member.Downed || !IsManhunter(member))
                participants.RemoveAt(i);
        }

        return participants.Count > 0;
    }

    internal List<Pawn>? FindRevengeCandidates(Pawn source)
    {
        if (activeTrial is not { } trial || (trial.Animal != source && !trial.PackMembers.Contains(source)))
            return null;

        District? district = source.GetDistrict();
        List<Pawn>? candidates = null;
        foreach (Pawn member in map.mapPawns.AllPawnsSpawned)
        {
            if (member != source && member != trial.Animal && member.Faction == source.Faction
                && member.Position.InHorDistOf(source.Position, 24f)
                && (member.def == source.def || source.RaceProps.crossAggroWith?.Contains(member.def) == true
                    || member.RaceProps.crossAggroWith?.Contains(source.def) == true)
                && !IsManhunter(member) && member.GetDistrict() == district)
            {
                (candidates ??= new()).Add(member);
            }
        }

        return candidates;
    }

    internal void RecordRevengeParticipants(List<Pawn> candidates)
    {
        if (activeTrial is not { } trial)
            return;

        foreach (Pawn member in candidates)
        {
            if (IsManhunter(member) && HuntingOrderMapComponent.IsTargetAggroed(member)
                && !trial.PackMembers.Contains(member))
                trial.PackMembers.Add(member);
        }
    }

    private static bool IsManhunter(Pawn animal) =>
        animal.MentalStateDef == MentalStateDefOf.Manhunter || animal.MentalStateDef == MentalStateDefOf.ManhunterPermanent;

    internal bool IsTracking(Pawn animal) => activeTrial?.Animal == animal;

    internal void NotifyExitedMap(Pawn animal)
    {
        if (activeTrial is { } trial && trial.Animal == animal && !animal.Dead && animal.Map == null)
            trial.Escaped = true;
    }

    private void FinishTrial(ActiveTrial trial, CalibrationTrialOutcome outcome, int elapsed)
    {
        Pawn target = trial.Animal;
        var record = new CalibrationTrialRecord(trial.Name, target.kindDef.defName, trial.PackSize,
            trial.Hunters.Length, trial.Prediction.ZeroDownedProbability, trial.Prediction.ExpectedRetaliationProbability,
            trial.Downed.Count(downed => downed), trial.Killed.Count(killed => killed), trial.PeakDamage,
            outcome, elapsed, trial.PrimaryKillTicks);
        (trials ??= new()).Add(record);
        StopTracking();

        Log.Message($"[OptimalHunting] Calibration {trial.Name} ended after {elapsed} ticks ({outcome}). " +
            $"Predicted zero downed or killed: {record.PredictedZeroDownedProbability:P1}. " +
            $"Downed: {record.ColonistsDowned}. Killed: {record.ColonistsKilled}. Peak damage: {record.MaxHunterDamageRatio:P1}.");
    }

    public bool ExportCsv(out string outputPath)
    {
        outputPath = string.Empty;
        if (!Prefs.DevMode)
            return false;

        try
        {
            outputPath = Path.Combine(GenFilePaths.ConfigFolderPath, "OptimalHunting_Calibration.csv");
            File.WriteAllText(outputPath, CalibrationAnalyzer.FormatCsv((IReadOnlyList<CalibrationTrialRecord>?)trials ?? []));
            return true;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Log.Warning($"[OptimalHunting] Could not export calibration CSV. {exception.Message}");
            return false;
        }
    }

    public string GetSummaryReport() => CalibrationAnalyzer.FormatSummaryReport((IReadOnlyList<CalibrationTrialRecord>?)trials ?? []);

    public void ClearTrials()
    {
        StopTracking();
        trials = null;
    }

    private void StopTracking()
    {
        ActiveTrial? trial = activeTrial;
        activeTrial = null;
        if (trial is { OwnsOrder: true })
            map.GetComponent<HuntingOrderMapComponent>().EndCalibrationOrder(trial.Animal);
    }

    public override void MapRemoved()
    {
        if (activeTrial is { } trial)
            FinishTrial(trial, CalibrationTrialOutcome.Interrupted, Find.TickManager.TicksGame - trial.StartTick);
    }

    public override void ExposeData()
    {
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
            ClearTrials();
    }

    private sealed class ActiveTrial(string name, Pawn animal, Pawn[] hunters, HuntRiskEstimate prediction,
        int packSize, int startTick, bool ownsOrder)
    {
        public string Name { get; } = name;
        public Pawn Animal { get; } = animal;
        public Pawn[] Hunters { get; } = hunters;
        public HuntRiskEstimate Prediction { get; } = prediction;
        public int PackSize { get; } = packSize;
        public List<Pawn> PackMembers { get; } = new();
        public int StartTick { get; } = startTick;
        public bool OwnsOrder { get; } = ownsOrder;
        public bool HuntStarted { get; set; }
        public bool Escaped { get; set; }
        public int? PrimaryKillTicks { get; set; }
        public bool[] Downed { get; } = new bool[hunters.Length];
        public bool[] Killed { get; } = new bool[hunters.Length];
        public float PeakDamage { get; set; }
    }
}
