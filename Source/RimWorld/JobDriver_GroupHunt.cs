using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using OptimalHunting.Domain;
using RimWorld;
using Verse;
using Verse.AI;

namespace OptimalHunting.RimWorldIntegration;

public sealed class JobDriver_GroupHunt : JobDriver
{
    private const TargetIndex VictimIndex = TargetIndex.A;
    private const TargetIndex CorpseIndex = TargetIndex.B;
    private const TargetIndex StorageIndex = TargetIndex.C;
    private const int MaxHuntTicks = 5000;
    private const int DecisionInterval = 20;
    private const int ExecutionTicks = 180;

    private HuntingOrderMapComponent? component;
    private HuntingPartySnapshot? binding;
    private Toil? collectCorpse;
    private int nextDecisionTick;
    private int? rallyAttemptStartTick;
    private int engagementStartTick = -1;
    private int? executionStartTick;

    private Pawn? Victim => job.GetTarget(VictimIndex).Pawn;

    public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

    public override void ExposeData()
    {
        base.ExposeData();
        Scribe_Values.Look(ref engagementStartTick, "engagementStartTick", -1);
    }

    protected override IEnumerable<Toil> MakeNewToils()
    {
        AddFinishAction(_ =>
        {
            if (Victim is { } victim)
            {
                (component ?? pawn.MapHeld?.GetComponent<HuntingOrderMapComponent>())
                    ?.NotifyMemberJobEnded(victim.thingIDNumber, pawn, binding);
            }
        });

        this.FailOn(() => pawn.Drafted || pawn.Downed || pawn.InMentalState || job.playerForced
            || Victim is not { } victim
            || (!victim.Dead && (!victim.Spawned || victim.Map != pawn.Map || victim.IsForbidden(pawn))));

        Toil rally = ToilMaker.MakeToil("GroupHuntRally");
        Toil engage = ToilMaker.MakeToil("GroupHuntEngage");
        Toil melee = Toils_Combat.FollowAndMeleeAttack(VictimIndex, () => pawn.meleeVerbs.TryMeleeAttack(Victim!));
        Toil corpseCollection = Toils_General.Do(StartCollectCorpse);
        collectCorpse = corpseCollection;

        rally.defaultCompleteMode = ToilCompleteMode.Never;
        rally.initAction = () =>
        {
            nextDecisionTick = 0;
            if (Victim is { Dead: false } victim)
                BindParty(victim);
        };
        rally.tickIntervalAction = _ =>
        {
            if (!TryGetLiveParty(out Pawn? victim, out HuntingPartySnapshot? party))
                return;

            // Retaliation bypasses the movement and polling delay.
            if (party.Phase == PartyPhase.Engaging || HuntingOrderMapComponent.IsTargetAggroed(victim))
            {
                component!.NotifyTargetAggroed(victim);
                JumpToToil(engage);
                return;
            }

            int now = Find.TickManager.TicksGame;
            if (now < nextDecisionTick)
                return;
            HuntingConfig config = HuntingOrderMapComponent.Config;
            rallyAttemptStartTick ??= now;
            nextDecisionTick = now + DecisionInterval;
            if (!component!.IsGroupWeaponEligible(pawn, victim, config, activeMembersOnly: false))
            {
                EndJobWith(JobCondition.Incompletable);
                return;
            }

            if (HuntingOrderMapComponent.IsAtRally(pawn, party.RallyCell))
            {
                pawn.pather.StopDead();
                component.NotifyMemberArrived(victim.thingIDNumber, pawn, config);
            }

            if (component.ShouldEngage(victim, config))
            {
                JumpToToil(engage);
                return;
            }

            if (party.ArrivedHunterIds.Contains(pawn.thingIDNumber))
                return;

            if (pawn.pather.Moving)
            {
                if (pawn.pather.Destination.IsValid
                    && TacticalPositionFinder.ToGridPoint(pawn.pather.Destination.Cell).DistanceSquaredTo(party.RallyCell)
                        <= TacticalPositionFinder.RallyArrivalRadius * TacticalPositionFinder.RallyArrivalRadius)
                    return;

                pawn.pather.StopDead();
                Map.pawnDestinationReservationManager.ReleaseClaimedBy(pawn, job);
            }

            if (TacticalPositionFinder.TryFindRallyDestination(pawn, party.RallyCell, out IntVec3 destination))
                MoveTo(destination);
            else if (party.ArrivedHunterIds.Count == 0 && now - rallyAttemptStartTick.Value >= config.RallyTimeoutTicks)
                EndJobWith(JobCondition.Incompletable);
        };

        engage.defaultCompleteMode = ToilCompleteMode.Never;
        engage.initAction = () =>
        {
            pawn.pather.StopDead();
            nextDecisionTick = 0;
        };
        engage.tickIntervalAction = _ =>
        {
            if (!TryEngage(rally, out Pawn? victim))
                return;

            int now = Find.TickManager.TicksGame;
            if (now < nextDecisionTick || pawn.stances.FullBodyBusy)
                return;
            nextDecisionTick = now + DecisionInterval;
            HuntingConfig config = HuntingOrderMapComponent.Config;
            if (!component!.IsGroupWeaponEligible(pawn, victim, config, activeMembersOnly: true))
            {
                EndJobWith(JobCondition.Incompletable);
                return;
            }

            if (CanExecute(victim))
            {
                ExecuteDownedVictim(victim, now);
                return;
            }

            executionStartTick = null;
            if (pawn.equipment.Primary.def.IsRangedWeapon)
                EngageAtRange(victim, config, now);
            else
                JumpToToil(melee);
        };

        melee.AddPreTickIntervalAction(_ =>
        {
            if (!TryEngage(rally, out Pawn? victim))
                return;
            if (CanExecute(victim) || pawn.equipment?.Primary?.def.IsRangedWeapon != false)
            {
                JumpToToil(engage);
                return;
            }
            if (victim.RaceProps.DeathActionWorker?.DangerousInMelee == true)
            {
                EndJobWith(JobCondition.Incompletable);
                return;
            }
            int now = Find.TickManager.TicksGame;
            if (now >= nextDecisionTick)
            {
                nextDecisionTick = now + DecisionInterval;
                if (!component!.IsGroupWeaponEligible(pawn, victim, HuntingOrderMapComponent.Config, activeMembersOnly: true))
                    EndJobWith(JobCondition.Incompletable);
            }
        });

        yield return rally;
        yield return engage;
        yield return melee;
        yield return Toils_Jump.Jump(engage);
        yield return corpseCollection;
        yield return Toils_Goto.GotoThing(CorpseIndex, PathEndMode.ClosestTouch)
            .FailOnDespawnedNullOrForbidden(CorpseIndex)
            .FailOnSomeonePhysicallyInteracting(CorpseIndex);
        yield return Toils_Haul.StartCarryThing(CorpseIndex);
        Toil carryToStorage = Toils_Haul.CarryHauledThingToCell(StorageIndex, PathEndMode.ClosestTouch);
        yield return carryToStorage;
        yield return Toils_Haul.PlaceHauledThingInCell(StorageIndex, carryToStorage, true);
    }

    public override void Notify_PatherFailed()
    {
        if (Victim is { Dead: true } && !job.GetTarget(CorpseIndex).IsValid && collectCorpse != null)
            JumpToToil(collectCorpse);
        else
            base.Notify_PatherFailed();
    }

    private void BindParty(Pawn victim)
    {
        component ??= pawn.Map.GetComponent<HuntingOrderMapComponent>();
        binding ??= component?.GetPartyForJob(victim);
    }

    internal void BindRestoredParty(HuntingOrderMapComponent owner, HuntingPartySnapshot party)
    {
        component = owner;
        binding = party;
    }

    private bool TryGetLiveParty([NotNullWhen(true)] out Pawn? victim, [NotNullWhen(true)] out HuntingPartySnapshot? party)
    {
        victim = Victim;
        party = null;
        if (victim == null)
        {
            EndJobWith(JobCondition.Incompletable);
            return false;
        }

        if (victim.Dead)
        {
            JumpToToil(collectCorpse!);
            return false;
        }

        if (engagementStartTick >= 0 && Find.TickManager.TicksGame - engagementStartTick >= MaxHuntTicks)
        {
            EndJobWith(JobCondition.Incompletable);
            return false;
        }

        BindParty(victim);
        party = component?.GetPartyForJob(victim);
        if (party == null || party != binding || !party.AssignedHunterIds.Contains(pawn.thingIDNumber))
        {
            EndJobWith(JobCondition.Incompletable);
            return false;
        }

        return true;
    }

    private bool TryEngage(Toil rally, [NotNullWhen(true)] out Pawn? victim)
    {
        if (!TryGetLiveParty(out victim, out HuntingPartySnapshot? party))
            return false;
        if (party.Phase != PartyPhase.Engaging)
        {
            JumpToToil(rally);
            return false;
        }

        if (engagementStartTick < 0)
            engagementStartTick = Find.TickManager.TicksGame;
        return true;
    }

    private static bool CanExecute(Pawn victim) =>
        victim.Downed && victim.RaceProps.DeathActionWorker?.DangerousInMelee != true;

    private void ExecuteDownedVictim(Pawn victim, int now)
    {
        if (!pawn.CanReachImmediate(victim, PathEndMode.Touch))
        {
            executionStartTick = null;
            if (!pawn.pather.Moving || pawn.pather.Destination.Thing != victim)
                pawn.pather.StartPath(victim, PathEndMode.Touch);
            return;
        }

        pawn.pather.StopDead();
        executionStartTick ??= now;
        if (now - executionStartTick.Value < ExecutionTicks)
            return;

        ExecutionUtility.DoHuntingExecution(pawn, victim);
        pawn.records.Increment(RecordDefOf.AnimalsSlaughtered);
        JumpToToil(collectCorpse!);
    }

    private void EngageAtRange(Pawn victim, HuntingConfig config, int now)
    {
        if (pawn.pather.Moving || pawn.equipment.PrimaryEq?.PrimaryVerb is not { } verb)
            return;

        var (shooters, melee) = component!.GetAlliedPositions(victim, pawn);
        if (!TacticalPositionFinder.TryFindTacticalPosition(pawn, victim, verb, config, shooters, melee, out IntVec3 cell))
        {
            nextDecisionTick = now + 3 * DecisionInterval;
            return;
        }

        if (cell != pawn.Position)
            MoveTo(cell);
        else
            verb.TryStartCastOn(victim, canHitNonTargetPawns: false, preventFriendlyFire: true);
    }

    private void MoveTo(IntVec3 cell)
    {
        PawnDestinationReservationManager destinations = Map.pawnDestinationReservationManager;
        destinations.ReleaseClaimedBy(pawn, job);
        destinations.Reserve(pawn, job, cell);
        pawn.pather.StartPath(cell, PathEndMode.OnCell);
    }

    private void StartCollectCorpse()
    {
        pawn.pather.StopDead();
        if (Victim?.Corpse is not { Spawned: true } corpse || corpse.Map != Map
            || !corpse.Position.InAllowedArea(pawn)
            || !pawn.CanReach(corpse, PathEndMode.ClosestTouch, Danger.Some)
            || !pawn.Reserve(corpse, job, maxPawns: 1, errorOnFailed: false))
        {
            EndJobWith(JobCondition.Succeeded);
            return;
        }

        corpse.SetForbidden(false, false);
        if (!StoreUtility.TryFindBestBetterStoreCellFor(corpse, pawn, Map, StoragePriority.Unstored,
                pawn.Faction, out IntVec3 storageCell)
            || !storageCell.InAllowedArea(pawn) || !pawn.Reserve(storageCell, job, errorOnFailed: false))
        {
            EndJobWith(JobCondition.Succeeded);
            return;
        }

        job.SetTarget(CorpseIndex, corpse);
        job.SetTarget(StorageIndex, storageCell);
        job.count = 1;
        TaleRecorder.RecordTale(TaleDefOf.Hunted, pawn, corpse.InnerPawn);
    }
}
