using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using OptimalHunting.Domain;
using RimWorld;
using Verse;

namespace OptimalHunting;

public sealed class HuntingOrderMapComponent : MapComponent
{
    private const int PruneInterval = 600;
    private readonly HuntOrderRegistry orders = new();
    private readonly HashSet<int> validAnimalIds = new();
    private List<SavedOrder>? savedOrders;
    private int? changingDesignationFor;

    public HuntingOrderMapComponent(Map map) : base(map) { }

    public bool TryGetOrder(Pawn animal, [NotNullWhen(true)] out HuntOrder? order) =>
        orders.TryGetOrder(animal.thingIDNumber, out order);

    public void ToggleOrder(Pawn animal, HuntOrderMode mode)
    {
        if (!CombatSnapshotMapper.IsHuntableAnimal(animal, map))
            return;

        if (orders.ToggleOrder(animal.thingIDNumber, mode))
            ApplyOrder(animal);
        else
            SyncDesignation(animal, active: false);
    }

    public void SetOrder(Pawn animal, HuntOrderMode mode, int? requestedCount = null)
    {
        if (!CombatSnapshotMapper.IsHuntableAnimal(animal, map))
            return;

        orders.SetOrder(animal.thingIDNumber, mode, requestedCount);
        ApplyOrder(animal);
    }

    public void CancelOrder(Pawn animal)
    {
        if (animal.Map != map)
            return;

        orders.OnExternalHuntRemoved(animal.thingIDNumber);
        SyncDesignation(animal, active: false);
    }

    internal void OnExternalHuntDesignated(Pawn animal)
    {
        if (changingDesignationFor == animal.thingIDNumber || !CombatSnapshotMapper.IsHuntableAnimal(animal, map)
            || TryGetOrder(animal, out _))
        {
            return;
        }

        HuntingConfig config = OptimalHuntingMod.Settings?.ToConfig() ?? HuntingConfig.Defaults;
        orders.OnExternalHuntDesignated(animal.thingIDNumber, config.DefaultHuntMode);
        if (TryGetOrder(animal, out HuntOrder? order))
            ShowPartyForecast(animal, order, config);
    }

    internal void OnExternalHuntRemoved(Pawn animal)
    {
        if (changingDesignationFor != animal.thingIDNumber)
            orders.OnExternalHuntRemoved(animal.thingIDNumber);
    }

    public override void ExposeData()
    {
        base.ExposeData();
        if (Scribe.mode == LoadSaveMode.Saving)
        {
            IReadOnlyList<HuntOrder> snapshot = orders.SnapshotAll();
            savedOrders = new List<SavedOrder>(snapshot.Count);
            foreach (HuntOrder order in snapshot)
            {
                savedOrders.Add(new SavedOrder
                {
                    AnimalId = order.AnimalId,
                    Mode = order.Mode,
                    RequestedCount = order.RequestedHunterCount.GetValueOrDefault()
                });
            }
        }

        Scribe_Collections.Look(ref savedOrders, "optimalHuntingOrders", LookMode.Deep);
        if (Scribe.mode == LoadSaveMode.PostLoadInit && savedOrders != null)
        {
            foreach (SavedOrder? order in savedOrders)
            {
                if (order == null)
                {
                    Log.Warning("[OptimalHunting] Skipped a null hunt order while loading.");
                    continue;
                }

                orders.SetOrder(order.AnimalId, order.Mode, order.RequestedCount);
            }
            savedOrders = null;
        }
        else if (Scribe.mode == LoadSaveMode.Saving)
        {
            savedOrders = null;
        }
    }

    public override void FinalizeInit()
    {
        base.FinalizeInit();
        ReconcileOrders(importExistingDesignations: true);
    }

    public override void MapComponentTick()
    {
        if (Find.TickManager.TicksGame % PruneInterval == 0)
            ReconcileOrders(importExistingDesignations: false);
    }

    private void ReconcileOrders(bool importExistingDesignations)
    {
        DefaultHuntMode defaultMode = OptimalHuntingMod.Settings?.DefaultHuntMode
            ?? HuntingConfig.Defaults.DefaultHuntMode;
        validAnimalIds.Clear();
        foreach (Designation designation in map.designationManager.SpawnedDesignationsOfDef(DesignationDefOf.Hunt))
        {
            if (designation.target.Thing is not Pawn animal || !CombatSnapshotMapper.IsHuntableAnimal(animal, map))
                continue;

            validAnimalIds.Add(animal.thingIDNumber);
            if (importExistingDesignations)
                orders.OnExternalHuntDesignated(animal.thingIDNumber, defaultMode);
        }

        orders.Prune(validAnimalIds.Contains);
    }

    private void ApplyOrder(Pawn animal)
    {
        SyncDesignation(animal, active: true);
        if (TryGetOrder(animal, out HuntOrder? order))
            ShowPartyForecast(animal, order, OptimalHuntingMod.Settings?.ToConfig() ?? HuntingConfig.Defaults);
    }

    private void SyncDesignation(Pawn animal, bool active)
    {
        DesignationManager manager = map.designationManager;
        Designation? existing = manager.DesignationOn(animal, DesignationDefOf.Hunt);
        int? previous = changingDesignationFor;
        changingDesignationFor = animal.thingIDNumber;
        try
        {
            if (active && existing == null)
            {
                manager.RemoveAllDesignationsOn(animal);
                manager.AddDesignation(new Designation(animal, DesignationDefOf.Hunt));
            }
            else if (!active && existing != null)
                manager.RemoveDesignation(existing);
        }
        finally
        {
            changingDesignationFor = previous;
        }
    }

    private void ShowPartyForecast(Pawn animal, HuntOrder order, HuntingConfig config)
    {
        AnimalThreatSnapshot threat = CombatSnapshotMapper.MapAnimal(animal);
        var candidates = new List<HunterSnapshot>();
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
        {
            if (order.Mode == HuntOrderMode.Priority && CombatSnapshotMapper.IsBusyWithEmergencyOrProtectedJob(pawn))
                continue;

            if (CombatSnapshotMapper.TryMapHunter(pawn, animal, config, out HunterSnapshot? hunter))
                candidates.Add(hunter);
        }

        int? requestedCount = order.Mode == HuntOrderMode.Solo ? 1 : order.RequestedHunterCount;
        PartySelectionResult result = requestedCount is int count
            ? HuntingPartySelector.SelectFixedCountParty(threat, candidates, count, config)
            : HuntingPartySelector.SelectAutoParty(threat, candidates, config);

        string mode = order.Mode switch
        {
            HuntOrderMode.Solo => "Solo Hunt",
            HuntOrderMode.Priority => "Priority Hunt",
            _ => "Auto Hunt"
        };
        int selected = result.SelectedHunterIds.Count;
        string forecast = selected == 0
            ? "No eligible hunters."
            : $"Estimated chance of zero colonists downed: {result.RiskEstimate.ZeroDownedProbability:P0} with {selected} {(selected == 1 ? "hunter" : "hunters")}.";
        if (order.Mode == HuntOrderMode.ManualCount && result.InsufficientHunters && requestedCount is int requested)
            forecast += $" Requested {requested} hunters, forecast includes {selected}.";
        if (!result.MeetsTargetThreshold)
            forecast += $" Available hunters in this order cannot reach the {config.TargetSuccessProbability:P0} target.";

        Messages.Message($"{mode} marked for {animal.LabelShort}. {forecast}", animal,
            selected > 0 && result.MeetsTargetThreshold && !result.InsufficientHunters
                ? MessageTypeDefOf.SilentInput : MessageTypeDefOf.CautionInput, false);
    }

    private sealed class SavedOrder : IExposable
    {
        public int AnimalId;
        public HuntOrderMode Mode;
        public int RequestedCount;

        public SavedOrder() { }

        public void ExposeData()
        {
            Scribe_Values.Look(ref AnimalId, "animalId");
            Scribe_Values.Look(ref Mode, "mode");
            Scribe_Values.Look(ref RequestedCount, "requestedCount");
        }
    }
}
