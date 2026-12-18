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
    private readonly List<GridPoint> alliedShooterPositions = new();
    private readonly List<GridPoint> alliedMeleePositions = new();
    private readonly HashSet<int> validAnimalIds = new();
    private List<SavedOrder>? savedOrders;
    private Dictionary<int, Pawn[]>? calibrationRestrictedHunters;
    private int? changingDesignationFor;

    public HuntingOrderMapComponent(Map map) : base(map) { }

    public bool TryGetOrder(Pawn animal, [NotNullWhen(true)] out HuntOrder? order) =>
        orders.TryGetOrder(animal.thingIDNumber, out order);

    internal static HuntingConfig Config => OptimalHuntingMod.Settings?.ToConfig() ?? HuntingConfig.Defaults;

    public void ToggleOrder(Pawn animal, HuntOrderMode mode)
    {
        if (!CombatSnapshotMapper.IsHuntableAnimal(animal, map))
            return;

        calibrationRestrictedHunters?.Remove(animal.thingIDNumber);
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

        calibrationRestrictedHunters?.Remove(animal.thingIDNumber);
        InvalidateOrderPlan(animal.thingIDNumber);
        orders.SetOrder(animal.thingIDNumber, mode, requestedCount);
        ApplyOrder(animal);
    }

    public void CancelOrder(Pawn animal)
    {
        if (animal.Map != map)
            return;

        calibrationRestrictedHunters?.Remove(animal.thingIDNumber);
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
            ShowPartyForecast(animal, order, EnsurePartyPlan(animal, order).Selection, config);
    }

    internal void OnExternalHuntRemoved(Pawn animal)
    {
        if (changingDesignationFor != animal.thingIDNumber)
        {
            if (CombatSnapshotMapper.IsHuntableAnimal(animal, map))
                calibrationRestrictedHunters?.Remove(animal.thingIDNumber);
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
                if (calibrationRestrictedHunters?.ContainsKey(order.AnimalId) == true)
                    continue;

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
            calibrationRestrictedHunters = null;
            parties.ClearAll();
            plans.Clear();
            partiesToRestore.Clear();
            alliedShooterPositions.Clear();
            alliedMeleePositions.Clear();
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
                : EnsurePartyPlan(animal, order).Selection;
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

    private PartyPlan EnsurePartyPlan(Pawn animal, HuntOrder order)
    {
        int now = Find.TickManager.TicksGame;
        int animalId = order.AnimalId;
        if (partiesToRestore.Remove(animalId))
            return BuildPartyPlan(animal, order, now, forPriorityCallup: false, restoring: true);

        if (plans.TryGetValue(animalId, out PartyPlan? plan))
        {
            if (now < plan.RefreshTick)
                return plan;

            if (RefreshActiveParty(animal, plan, now))
                return plan;

            if (plan.Members.Count == 1 && plan.Members[0].CurJob is { } job
                && job.def == JobDefOf.Hunt && job.targetA.Pawn == animal)
            {
                plan.RefreshTick = now + PartyPlanInterval;
                return plan;
            }
        }

        return BuildPartyPlan(animal, order, now, forPriorityCallup: false);
    }

    private (PartySelectionResult Selection, List<Pawn> Members, bool RestoringGroup) SelectParty(
        Pawn animal, HuntOrder order, IEnumerable<Pawn> candidatePawns, HuntingConfig config,
        bool forPriorityCallup, bool restoring, int? fixedCount = null)
    {
        AnimalThreatSnapshot threat = CombatSnapshotMapper.MapAnimal(animal);
        var candidates = new List<HunterSnapshot>();
        var runningHunters = new List<HunterSnapshot>();
        var pawns = new Dictionary<int, Pawn>();
        foreach (Pawn pawn in candidatePawns)
        {
            if (!forPriorityCallup && pawn.CurJob is { } current && current.targetA.Pawn != animal
                && (current.def == JobDefOf.Hunt || current.def == OptimalHuntingDefOf.OptimalHunting_GroupHunt))
                continue;

            bool running = restoring && IsWorkingGroupHunt(pawn, animal);
            if (!CombatSnapshotMapper.TryMapHunter(pawn, animal, config, out HunterSnapshot? hunter,
                requireTargetReservation: !running, forPriorityCallup: forPriorityCallup)
                || (hunter.IsMelee && animal.RaceProps.DeathActionWorker?.DangerousInMelee == true))
            {
                continue;
            }

            candidates.Add(hunter);
            pawns.Add(hunter.PawnId, pawn);
            if (running)
                runningHunters.Add(hunter);
        }

        int? requestedCount = fixedCount ?? (order.Mode == HuntOrderMode.Solo ? 1 : order.RequestedHunterCount);
        bool restoringGroup = runningHunters.Count > 0 && requestedCount != 1;
        PartySelectionResult result = restoringGroup
            ? HuntingPartySelector.RestoreGroup(threat, candidates, runningHunters, requestedCount, config)
            : requestedCount is int count
                ? HuntingPartySelector.SelectFixedCountParty(threat, candidates, count, config)
                : HuntingPartySelector.SelectAutoParty(threat, candidates, config);

        var members = new List<Pawn>(result.SelectedHunterIds.Count);
        foreach (int id in result.SelectedHunterIds)
            members.Add(pawns[id]);

        return (result, members, restoringGroup);
    }

    private PartyPlan BuildPartyPlan(Pawn animal, HuntOrder order, int now, bool forPriorityCallup,
        bool restoring = false)
    {
        HuntingConfig config = Config;
        Pawn[]? calibrationCandidates = null;
        calibrationRestrictedHunters?.TryGetValue(order.AnimalId, out calibrationCandidates);
        IEnumerable<Pawn> candidates = calibrationCandidates is null
            ? map.mapPawns.FreeColonistsSpawned : calibrationCandidates;
        var (result, members, restoringGroup) = SelectParty(animal, order, candidates, config,
            forPriorityCallup, restoring, calibrationCandidates?.Length);
        parties.ClearParty(order.AnimalId);
        if (members.Count >= 2)
            CreateParty(animal, order, result.SelectedHunterIds, members, now, config);

        var plan = new PartyPlan(result, members, now + PartyPlanInterval)
        {
            SoloHunterId = members.Count == 1 && !restoringGroup ? members[0].thingIDNumber : null
        };
        plans[order.AnimalId] = plan;
        if (restoringGroup && parties.TryGetParty(order.AnimalId, out HuntingPartySnapshot? party))
        {
            foreach (Pawn hunter in members)
            {
                if (IsWorkingGroupHunt(hunter, animal) && hunter.jobs.curDriver is JobDriver_GroupHunt driver)
                    driver.BindRestoredParty(this, party);
            }
        }
        return plan;
    }

    private void CreateParty(Pawn animal, HuntOrder order, IReadOnlyList<int> ids, List<Pawn> members, int now,
        HuntingConfig config)
    {
        bool aggroed = IsTargetOrPackAggroed(animal);
        IntVec3 rallyCell = animal.Position;
        if (!aggroed && !TacticalPositionFinder.TryFindRallyCell(animal, members, config, out rallyCell))
            return;

        parties.CreateOrUpdateParty(order.AnimalId, order.Mode, ids, TacticalPositionFinder.ToGridPoint(rallyCell), now);
        if (aggroed)
            NotifyTargetAggroed(animal);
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

    internal bool TryStartCalibrationPriorityHunt(Pawn animal, IReadOnlyList<Pawn> candidates,
        out IReadOnlyList<Pawn> hunters, [NotNullWhen(true)] out HuntRiskEstimate? prediction)
    {
        hunters = System.Array.Empty<Pawn>();
        prediction = null;
        if (!Prefs.DevMode || !OptimalHuntingBootstrap.HarmonyReady || candidates.Count == 0
            || !CombatSnapshotMapper.IsHuntableAnimal(animal, map) || HasHuntOrder(animal)
            || OwnsCalibrationOrder(animal))
            return false;

        (calibrationRestrictedHunters ??= new()).Add(animal.thingIDNumber, candidates.ToArray());
        orders.SetOrder(animal.thingIDNumber, HuntOrderMode.Priority);
        if (!TryGetOrder(animal, out HuntOrder? order))
        {
            EndCalibrationOrder(animal);
            return false;
        }

        SyncDesignation(animal, active: true);
        PartySelectionResult selection = DispatchPriorityHunt(animal, order);
        prediction = selection.RiskEstimate;
        if (plans.TryGetValue(animal.thingIDNumber, out PartyPlan? plan)
            && plan.Members.Count == candidates.Count
            && plan.Members.All(pawn => IsWorkingHunt(pawn, animal)))
        {
            hunters = plan.Members;
            return true;
        }

        EndCalibrationOrder(animal);
        return false;
    }

    internal bool HasCalibrationOwnedOrders => calibrationRestrictedHunters is { Count: > 0 };

    internal bool OwnsCalibrationOrder(Pawn animal) =>
        calibrationRestrictedHunters?.ContainsKey(animal.thingIDNumber) == true;

    internal void EndCalibrationOrder(Pawn animal)
    {
        int id = animal.thingIDNumber;
        if (calibrationRestrictedHunters?.Remove(id) != true)
            return;

        orders.OnExternalHuntRemoved(id);
        InvalidateOrderPlan(id);
        SyncDesignation(animal, active: false);
    }

    internal bool HasHuntOrder(Pawn animal) =>
        TryGetOrder(animal, out _) || map.designationManager.DesignationOn(animal, DesignationDefOf.Hunt) != null;

    internal (HuntRiskEstimate? Prediction, IReadOnlyList<Pawn> Hunters) PreviewCalibrationParty(Pawn animal)
    {
        plans.TryGetValue(animal.thingIDNumber, out PartyPlan? plan);
        if (plan is { Members.Count: > 1 })
            return (plan.Selection.RiskEstimate, plan.Members);

        var running = map.mapPawns.FreeColonistsSpawned.Where(pawn => IsWorkingHunt(pawn, animal)).ToArray();
        if (running.Length > 0)
        {
            if (plan is { Members.Count: 1 } && running.Length == 1 && plan.Members[0] == running[0])
                return (plan.Selection.RiskEstimate, plan.Members);

            HuntingConfig config = Config;
            var snapshots = new List<HunterSnapshot>(running.Length);
            foreach (Pawn hunter in running)
            {
                if (!CombatSnapshotMapper.TryMapHunter(hunter, animal, config, out HunterSnapshot? snapshot,
                    requireTargetReservation: false))
                    return (null, running);

                snapshots.Add(snapshot);
            }

            return (HuntRiskEvaluator.Evaluate(CombatSnapshotMapper.MapAnimal(animal), snapshots, config), running);
        }

        if (!HasHuntOrder(animal))
            return (null, running);

        if (plan != null)
            return (plan.Selection.RiskEstimate, plan.Members);

        TryGetOrder(animal, out HuntOrder? order);
        var defaultMode = OptimalHuntingMod.Settings?.DefaultHuntMode ?? HuntingConfig.Defaults.DefaultHuntMode;
        order ??= new HuntOrder(animal.thingIDNumber,
            defaultMode == DefaultHuntMode.SoloHunt ? HuntOrderMode.Solo : HuntOrderMode.Auto);
        var (selection, members, _) = SelectParty(animal, order, map.mapPawns.FreeColonistsSpawned, Config,
            forPriorityCallup: order.Mode == HuntOrderMode.Priority, restoring: false);
        return (selection.RiskEstimate, members);
    }

    internal static bool IsWorkingHunt(Pawn pawn, Pawn animal) =>
        pawn.CurJob is { } job && job.targetA.Pawn == animal
        && (job.def == JobDefOf.Hunt || job.def == OptimalHuntingDefOf.OptimalHunting_GroupHunt);

    internal bool TryGetManagedHunt(Pawn animal, out int? soloHunterId)
    {
        soloHunterId = null;
        if (!CombatSnapshotMapper.IsHuntableAnimal(animal, map)
            || !TryGetOrder(animal, out HuntOrder? order) || order.Mode == HuntOrderMode.Solo)
            return false;

        soloHunterId = EnsurePartyPlan(animal, order).SoloHunterId;
        return true;
    }

    internal bool TryCanPawnJoinGroupHunt(Pawn hunter, Pawn animal, bool forced)
    {
        int animalId = animal.thingIDNumber;
        if (forced || !parties.CanPawnJoinParty(animalId, hunter.thingIDNumber)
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
            int memberId = member.thingIDNumber;
            if (member == hunter || !party.AssignedHunterIds.Contains(memberId)
                || (activeMembersOnly && !IsWorkingGroupHunt(member, animal))
                || !CombatSnapshotMapper.TryMapHunter(member, animal, config, out HunterSnapshot? ally,
                    requireTargetReservation: false))
                continue;

            bool arrived = party.ArrivedHunterIds.Contains(memberId)
                && (party.Phase == PartyPhase.Engaging
                    ? IsNearEngagement(member, hunter, animal, ally)
                    : IsAtRally(member, party.RallyCell));
            if (!activeMembersOnly || arrived || CanEngageFromCurrentPosition(member, animal, ally.IsMelee))
                otherHunters.Add(ally);
        }

        AnimalThreatSnapshot threat = CombatSnapshotMapper.MapAnimal(animal);
        return otherHunters.Count == 0
            ? HuntRiskEvaluator.IsMeleeHunterSafeForSolo(threat, snapshot, config)
            : HuntRiskEvaluator.IsMeleeHunterSafeForGroup(threat, snapshot, otherHunters, config);
    }

    internal static bool IsAtRally(Pawn pawn, GridPoint rallyCell) =>
        pawn.Position.InAllowedArea(pawn) && TacticalPositionFinder.ToGridPoint(pawn.Position).DistanceSquaredTo(rallyCell)
            <= TacticalPositionFinder.RallyArrivalRadius * TacticalPositionFinder.RallyArrivalRadius;

    private static bool IsNearEngagement(Pawn member, Pawn hunter, Pawn animal, HunterSnapshot ally)
    {
        if (ally.IsMelee)
            return member.Position.DistanceTo(hunter.Position) <= 10f
                || member.Position.DistanceTo(animal.Position) <= 10f;

        float maxSupportRange = System.MathF.Max(ally.WeaponRange, 6f) + 6f;
        return member.Position.DistanceTo(animal.Position) <= maxSupportRange
            || member.Position.DistanceTo(hunter.Position) <= 10f;
    }

    private static bool CanEngageFromCurrentPosition(Pawn pawn, Pawn animal, bool isMelee) =>
        isMelee ? pawn.CanReachImmediate(animal, PathEndMode.Touch)
            : pawn.equipment.PrimaryEq?.PrimaryVerb?.CanHitTarget(animal) == true;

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

        int now = Find.TickManager.TicksGame;
        if (plans.TryGetValue(animal.thingIDNumber, out PartyPlan? plan) && now >= plan.RefreshTick)
            RefreshActiveParty(animal, plan, now);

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

    internal void NotifyAnimalAggroed(Pawn animal)
    {
        NotifyTargetAggroed(animal);
        foreach (Thing thing in map.listerThings.ThingsOfDef(animal.def))
        {
            if (thing is Pawn target && CombatSnapshotMapper.IsNearbyPackMember(target, animal, map))
                NotifyTargetAggroed(target);
        }
    }

    private bool IsTargetOrPackAggroed(Pawn animal)
    {
        if (IsTargetAggroed(animal))
            return true;

        foreach (Thing thing in map.listerThings.ThingsOfDef(animal.def))
        {
            if (thing is Pawn member && CombatSnapshotMapper.IsNearbyPackMember(member, animal, map)
                && IsTargetAggroed(member))
                return true;
        }
        return false;
    }

    private bool RefreshActiveParty(Pawn animal, PartyPlan plan, int now)
    {
        int animalId = animal.thingIDNumber;
        if (!parties.TryGetParty(animalId, out HuntingPartySnapshot? party))
            return false;
        if (!HasActiveMember(party, plan, animal))
            return false;

        plan.RefreshTick = now + PartyPlanInterval;
        if (party.Phase is PartyPhase.Forming or PartyPhase.Rallying)
        {
            if (IsTargetOrPackAggroed(animal))
                NotifyTargetAggroed(animal);
            else
            {
                List<Pawn> members = plan.Members.FindAll(member => party.AssignedHunterIds.Contains(member.thingIDNumber));
                if (TacticalPositionFinder.TryFindRallyCell(animal, members, Config, out IntVec3 rallyCell, party.RallyCell))
                {
                    GridPoint rallyPoint = TacticalPositionFinder.ToGridPoint(rallyCell);
                    parties.UpdateRallyCell(animalId, rallyPoint,
                        id => members.Exists(member => member.thingIDNumber == id && IsAtRally(member, rallyPoint)));
                }
                else
                    parties.ClearParty(animalId);
            }
        }
        return true;
    }

    internal (IReadOnlyList<GridPoint> Shooters, IReadOnlyList<GridPoint> Melee) GetAlliedPositions(
        Pawn animal, Pawn excludePawn)
    {
        alliedShooterPositions.Clear();
        alliedMeleePositions.Clear();
        int animalId = animal.thingIDNumber;
        if (parties.TryGetParty(animalId, out HuntingPartySnapshot? party)
            && plans.TryGetValue(animalId, out PartyPlan? plan))
        {
            foreach (Pawn member in plan.Members)
            {
                if (member != excludePawn && member.Spawned && !member.Downed && !member.Drafted
                    && !member.InMentalState && member.Map == map
                    && member.equipment?.Primary?.def is { IsWeapon: true } weapon
                    && party.AssignedHunterIds.Contains(member.thingIDNumber)
                    && IsWorkingGroupHunt(member, animal))
                {
                    List<GridPoint> positions = weapon.IsRangedWeapon ? alliedShooterPositions : alliedMeleePositions;
                    positions.Add(TacticalPositionFinder.ToGridPoint(member.Position));
                }
            }
        }
        return (alliedShooterPositions, alliedMeleePositions);
    }

    private static bool IsWorkingGroupHunt(Pawn pawn, Pawn animal) =>
        pawn.CurJob is { playerForced: false } job && job.def == OptimalHuntingDefOf.OptimalHunting_GroupHunt
        && job.targetA.Pawn == animal;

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
        public int? SoloHunterId { get; init; }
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
