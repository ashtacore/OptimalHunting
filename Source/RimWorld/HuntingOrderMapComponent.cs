using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using OptimalHunting.Domain;
using OptimalHunting.RimWorldIntegration;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalHunting;

public sealed class HuntingOrderMapComponent : MapComponent
{
    private const int PruneInterval = 600;
    private const int PartyPlanInterval = 180;
    private readonly HuntOrderRegistry orders = new();
    private readonly HuntingPartyCoordinator parties = new();
    private readonly Dictionary<int, PartyPlan> plans = new();
    private readonly HashSet<int> partiesToRestore = new();
    private readonly List<IntVec3> alliedShooterPositions = new();
    private readonly HashSet<int> validAnimalIds = new();
    private List<SavedOrder>? savedOrders;
    private int? changingDesignationFor;

    public HuntingOrderMapComponent(Map map) : base(map) { }

    public bool TryGetOrder(Pawn animal, [NotNullWhen(true)] out HuntOrder? order) =>
        orders.TryGetOrder(animal.thingIDNumber, out order);

    internal static HuntingConfig Config => OptimalHuntingMod.Settings?.ToConfig() ?? HuntingConfig.Defaults;

    public void ToggleOrder(Pawn animal, HuntOrderMode mode)
    {
        if (!CombatSnapshotMapper.IsHuntableAnimal(animal, map))
            return;

        InvalidateOrderPlan(animal.thingIDNumber);
        if (orders.ToggleOrder(animal.thingIDNumber, mode))
            ApplyOrder(animal);
        else
            SyncDesignation(animal, active: false);
    }

    public void SetOrder(Pawn animal, HuntOrderMode mode, int? requestedCount = null)
    {
        if (!CombatSnapshotMapper.IsHuntableAnimal(animal, map))
            return;

        InvalidateOrderPlan(animal.thingIDNumber);
        orders.SetOrder(animal.thingIDNumber, mode, requestedCount);
        ApplyOrder(animal);
    }

    public void CancelOrder(Pawn animal)
    {
        if (animal.Map != map)
            return;

        orders.OnExternalHuntRemoved(animal.thingIDNumber);
        InvalidateOrderPlan(animal.thingIDNumber);
        SyncDesignation(animal, active: false);
    }

    internal void OnExternalHuntDesignated(Pawn animal)
    {
        if (changingDesignationFor == animal.thingIDNumber || !CombatSnapshotMapper.IsHuntableAnimal(animal, map)
            || TryGetOrder(animal, out _))
        {
            return;
        }

        HuntingConfig config = Config;
        orders.OnExternalHuntDesignated(animal.thingIDNumber, config.DefaultHuntMode);
        if (TryGetOrder(animal, out HuntOrder? order))
            ShowPartyForecast(animal, order, EnsurePartyPlan(animal, order), config);
    }

    internal void OnExternalHuntRemoved(Pawn animal)
    {
        if (changingDesignationFor != animal.thingIDNumber)
        {
            orders.OnExternalHuntRemoved(animal.thingIDNumber);
            InvalidateOrderPlan(animal.thingIDNumber);
        }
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
        if (Scribe.mode == LoadSaveMode.PostLoadInit)
        {
            parties.ClearAll();
            plans.Clear();
            partiesToRestore.Clear();
            alliedShooterPositions.Clear();
            if (savedOrders == null)
                return;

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
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
        {
            if (pawn.CurJob is { } job && job.def == OptimalHuntingDefOf.OptimalHunting_GroupHunt
                && job.targetA.Pawn is { Dead: false } victim && TryGetOrder(victim, out HuntOrder? order)
                && order.Mode != HuntOrderMode.Solo)
            {
                partiesToRestore.Add(victim.thingIDNumber);
            }
        }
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
        foreach (int animalId in plans.Keys)
        {
            if (!validAnimalIds.Contains(animalId))
                InvalidateOrderPlan(animalId);
        }
        partiesToRestore.RemoveWhere(id => !validAnimalIds.Contains(id));
    }

    private void ApplyOrder(Pawn animal)
    {
        SyncDesignation(animal, active: true);
        if (TryGetOrder(animal, out HuntOrder? order))
        {
            PartySelectionResult result = order.Mode == HuntOrderMode.Priority
                ? DispatchPriorityHunt(animal, order)
                : EnsurePartyPlan(animal, order);
            ShowPartyForecast(animal, order, result, Config);
        }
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

    internal PartySelectionResult EnsurePartyPlan(Pawn animal, HuntOrder order)
    {
        int now = Find.TickManager.TicksGame;
        int animalId = order.AnimalId;
        if (partiesToRestore.Remove(animalId))
        {
            PartyPlan? restored = RestoreParty(animal, order, now);
            if (restored != null)
                return restored.Selection;
        }

        if (plans.TryGetValue(animalId, out PartyPlan? plan))
        {
            if (now < plan.RefreshTick)
                return plan.Selection;

            // Keep live assignments and the rally clock intact while their jobs are running.
            if (parties.TryGetParty(animalId, out HuntingPartySnapshot? party) && HasActiveMember(party, plan, animal))
            {
                plan.RefreshTick = now + PartyPlanInterval;
                return plan.Selection;
            }
        }

        return BuildPartyPlan(animal, order, now, forPriorityCallup: false).Selection;
    }

    private PartyPlan BuildPartyPlan(Pawn animal, HuntOrder order, int now, bool forPriorityCallup)
    {
        HuntingConfig config = Config;
        AnimalThreatSnapshot threat = CombatSnapshotMapper.MapAnimal(animal);
        var candidates = new List<HunterSnapshot>();
        var pawns = new Dictionary<int, Pawn>();
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
        {
            if (!forPriorityCallup && pawn.CurJob is { } current && current.targetA.Pawn != animal
                && (current.def == JobDefOf.Hunt || current.def == OptimalHuntingDefOf.OptimalHunting_GroupHunt))
                continue;

            if (!CombatSnapshotMapper.TryMapHunter(pawn, animal, config, out HunterSnapshot? hunter,
                forPriorityCallup: forPriorityCallup)
                || (hunter.IsMelee && animal.RaceProps.DeathActionWorker?.DangerousInMelee == true))
            {
                continue;
            }

            candidates.Add(hunter);
            pawns.Add(hunter.PawnId, pawn);
        }

        int? requestedCount = order.Mode == HuntOrderMode.Solo ? 1 : order.RequestedHunterCount;
        PartySelectionResult result = requestedCount is int count
            ? HuntingPartySelector.SelectFixedCountParty(threat, candidates, count, config)
            : HuntingPartySelector.SelectAutoParty(threat, candidates, config);

        var members = new List<Pawn>(result.SelectedHunterIds.Count);
        foreach (int id in result.SelectedHunterIds)
            members.Add(pawns[id]);

        parties.ClearParty(order.AnimalId);
        if (members.Count >= 2)
            CreateParty(animal, order, result.SelectedHunterIds, members, now, config);

        var plan = new PartyPlan(result, members, now + PartyPlanInterval);
        plans[order.AnimalId] = plan;
        return plan;
    }

    private PartyPlan? RestoreParty(Pawn animal, HuntOrder order, int now)
    {
        HuntingConfig config = Config;
        var hunters = new List<HunterSnapshot>();
        var members = new List<Pawn>();
        var ids = new List<int>();
        foreach (Pawn pawn in map.mapPawns.FreeColonistsSpawned)
        {
            if (!IsWorkingGroupHunt(pawn, animal) || !CombatSnapshotMapper.TryMapHunter(pawn, animal, config,
                out HunterSnapshot? hunter, requireTargetReservation: false))
                continue;

            hunters.Add(hunter);
            members.Add(pawn);
            ids.Add(hunter.PawnId);
        }

        if (members.Count == 0 || !CreateParty(animal, order, ids, members, now, config))
            return null;

        HuntRiskEstimate risk = HuntRiskEvaluator.Evaluate(CombatSnapshotMapper.MapAnimal(animal), hunters, config);
        var selection = new PartySelectionResult(ids, risk, risk.MeetsTargetThreshold, order.RequestedHunterCount,
            ids.Count < order.RequestedHunterCount.GetValueOrDefault());
        var plan = new PartyPlan(selection, members, now + PartyPlanInterval);
        plans[order.AnimalId] = plan;
        if (parties.TryGetParty(order.AnimalId, out HuntingPartySnapshot? party))
        {
            foreach (Pawn member in members)
            {
                if (member.jobs.curDriver is JobDriver_GroupHunt driver)
                    driver.BindRestoredParty(this, party);
            }
        }
        return plan;
    }

    private bool CreateParty(Pawn animal, HuntOrder order, IReadOnlyList<int> ids, List<Pawn> members, int now,
        HuntingConfig config)
    {
        bool aggroed = IsTargetAggroed(animal);
        IntVec3 rallyCell = animal.Position;
        if (!aggroed && !TacticalPositionFinder.TryFindRallyCell(animal, members, config, out rallyCell))
            return false;

        parties.CreateOrUpdateParty(order.AnimalId, order.Mode, ids, TacticalPositionFinder.ToGridPoint(rallyCell), now);
        if (aggroed)
            NotifyTargetAggroed(animal);
        return true;
    }

    private PartySelectionResult DispatchPriorityHunt(Pawn animal, HuntOrder order)
    {
        int animalId = animal.thingIDNumber;
        PartyPlan plan = BuildPartyPlan(animal, order, Find.TickManager.TicksGame, forPriorityCallup: true);
        if (plan.Members.Count == 1)
        {
            Pawn hunter = plan.Members[0];
            if (hunter.CanReserve(animal) && !CombatSnapshotMapper.IsBusyWithEmergencyOrProtectedJob(hunter)
                && !(hunter.CurJob is { } current && current.def == JobDefOf.Hunt && current.targetA.Pawn == animal))
            {
                hunter.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Hunt, animal), JobCondition.InterruptForced,
                    preToilReservationsCanFail: true);
            }
        }
        else if (parties.TryGetParty(animalId, out _))
        {
            foreach (Pawn hunter in plan.Members)
            {
                if (!CombatSnapshotMapper.IsHuntableAnimal(animal, map))
                    break;

                if (CombatSnapshotMapper.IsBusyWithEmergencyOrProtectedJob(hunter)
                    || !TryCanPawnJoinGroupHunt(hunter, animal, false))
                {
                    parties.RemoveMember(animalId, hunter.thingIDNumber, Find.TickManager.TicksGame, Config);
                    continue;
                }

                hunter.jobs.StartJob(MakeGroupJob(animal), JobCondition.InterruptForced);
                if (!IsWorkingGroupHunt(hunter, animal))
                    parties.RemoveMember(animalId, hunter.thingIDNumber, Find.TickManager.TicksGame, Config);
            }
        }

        return plan.Selection;
    }

    internal bool OverridesVanillaHunt(Pawn animal)
    {
        if (!CombatSnapshotMapper.IsHuntableAnimal(animal, map)
            || !TryGetOrder(animal, out HuntOrder? order) || order.Mode == HuntOrderMode.Solo)
            return false;

        PartySelectionResult selection = EnsurePartyPlan(animal, order);
        return selection.SelectedHunterIds.Count != 1 || parties.TryGetParty(order.AnimalId, out _);
    }

    internal bool TryCanPawnJoinGroupHunt(Pawn hunter, Pawn animal, bool forced)
    {
        int animalId = animal.thingIDNumber;
        if (!parties.CanPawnJoinParty(animalId, hunter.thingIDNumber)
            || map.designationManager.DesignationOn(animal, DesignationDefOf.Hunt) == null)
            return false;

        return IsGroupWeaponEligible(hunter, animal, Config, activeMembersOnly: false);
    }

    internal bool IsGroupWeaponEligible(Pawn hunter, Pawn animal, HuntingConfig config, bool activeMembersOnly)
    {
        if (!CombatSnapshotMapper.TryMapHunter(hunter, animal, config, out HunterSnapshot? snapshot,
            requireTargetReservation: false))
            return false;
        if (!snapshot.IsMelee)
            return true;
        if (!config.AllowGroupMelee || animal.RaceProps.DeathActionWorker?.DangerousInMelee == true
            || !parties.TryGetParty(animal.thingIDNumber, out HuntingPartySnapshot? party)
            || !plans.TryGetValue(animal.thingIDNumber, out PartyPlan? plan))
            return false;

        var otherHunters = new List<HunterSnapshot>(party.AssignedHunterIds.Count - 1);
        foreach (Pawn member in plan.Members)
        {
            if (member != hunter && party.AssignedHunterIds.Contains(member.thingIDNumber)
                && (!activeMembersOnly || IsWorkingGroupHunt(member, animal))
                && CombatSnapshotMapper.TryMapHunter(member, animal, config, out HunterSnapshot? ally,
                    requireTargetReservation: false))
                otherHunters.Add(ally);
        }

        AnimalThreatSnapshot threat = CombatSnapshotMapper.MapAnimal(animal);
        return otherHunters.Count == 0
            ? HuntRiskEvaluator.IsMeleeHunterSafeForSolo(threat, snapshot, config)
            : HuntRiskEvaluator.IsMeleeHunterSafeForGroup(threat, snapshot, otherHunters, config);
    }

    internal static Job MakeGroupJob(Pawn animal)
    {
        Job job = JobMaker.MakeJob(OptimalHuntingDefOf.OptimalHunting_GroupHunt, animal);
        job.preventFriendlyFire = true;
        return job;
    }

    internal HuntingPartySnapshot? GetPartyForJob(Pawn animal)
    {
        if (partiesToRestore.Contains(animal.thingIDNumber) && TryGetOrder(animal, out HuntOrder? order))
            EnsurePartyPlan(animal, order);

        return parties.TryGetParty(animal.thingIDNumber, out HuntingPartySnapshot? party) ? party : null;
    }

    internal void NotifyMemberArrived(int animalId, Pawn pawn, HuntingConfig config) =>
        parties.NotifyMemberArrived(animalId, pawn.thingIDNumber, Find.TickManager.TicksGame, config);

    internal bool ShouldEngage(Pawn animal, HuntingConfig config) =>
        parties.ShouldEngage(animal.thingIDNumber, Find.TickManager.TicksGame, config, IsTargetAggroed(animal));

    internal void NotifyMemberJobEnded(int animalId, Pawn pawn, HuntingPartySnapshot? binding)
    {
        if (!parties.TryGetParty(animalId, out HuntingPartySnapshot? party) || party != binding)
            return;

        parties.RemoveMember(animalId, pawn.thingIDNumber, Find.TickManager.TicksGame, Config);
        if (plans.TryGetValue(animalId, out PartyPlan? plan))
            plan.RefreshTick = 0;
    }

    internal void NotifyTargetAggroed(Pawn animal) => parties.OnTargetAggroed(animal.thingIDNumber);

    internal static bool IsTargetAggroed(Pawn animal) =>
        animal.InAggroMentalState || animal.HostileTo(Faction.OfPlayer);

    internal IReadOnlyList<IntVec3> GetAlliedShooterPositions(int animalId, Pawn excludePawn)
    {
        alliedShooterPositions.Clear();
        if (parties.TryGetParty(animalId, out HuntingPartySnapshot? party)
            && plans.TryGetValue(animalId, out PartyPlan? plan))
        {
            foreach (Pawn member in plan.Members)
            {
                if (member != excludePawn && member.Spawned && !member.Downed && !member.Drafted
                    && member.Map == map && member.equipment?.Primary?.def.IsRangedWeapon == true
                    && party.AssignedHunterIds.Contains(member.thingIDNumber)
                    && member.CurJob is { } job && job.def == OptimalHuntingDefOf.OptimalHunting_GroupHunt
                    && job.targetA.Pawn?.thingIDNumber == animalId)
                    alliedShooterPositions.Add(member.Position);
            }
        }
        return alliedShooterPositions;
    }

    private static bool IsWorkingGroupHunt(Pawn pawn, Pawn animal) =>
        pawn.CurJob is { } job && job.def == OptimalHuntingDefOf.OptimalHunting_GroupHunt && job.targetA.Pawn == animal;

    private static bool HasActiveMember(HuntingPartySnapshot party, PartyPlan plan, Pawn animal)
    {
        foreach (Pawn member in plan.Members)
        {
            if (party.AssignedHunterIds.Contains(member.thingIDNumber) && IsWorkingGroupHunt(member, animal))
                return true;
        }
        return false;
    }

    private void InvalidateOrderPlan(int animalId)
    {
        plans.Remove(animalId);
        parties.ClearParty(animalId);
        partiesToRestore.Remove(animalId);
    }

    private void ShowPartyForecast(Pawn animal, HuntOrder order, PartySelectionResult result, HuntingConfig config)
    {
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
        if (order.Mode == HuntOrderMode.ManualCount && result.InsufficientHunters && result.RequestedCount is int requested)
            forecast += $" Requested {requested} hunters, forecast includes {selected}.";
        if (!result.MeetsTargetThreshold)
            forecast += $" Available hunters in this order cannot reach the {config.TargetSuccessProbability:P0} target.";
        if (selected >= 2 && !parties.TryGetParty(order.AnimalId, out _))
            forecast += " No safe rally point is currently reachable by the selected hunters.";

        Messages.Message($"{mode} marked for {animal.LabelShort}. {forecast}", animal,
            selected > 0 && result.MeetsTargetThreshold && !result.InsufficientHunters
                ? MessageTypeDefOf.SilentInput : MessageTypeDefOf.CautionInput, false);
    }

    private sealed record PartyPlan(PartySelectionResult Selection, List<Pawn> Members, int InitialRefreshTick)
    {
        public int RefreshTick { get; set; } = InitialRefreshTick;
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
