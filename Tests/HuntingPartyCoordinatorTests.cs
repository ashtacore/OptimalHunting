using System;
using OptimalHunting.Domain;

internal static class HuntingPartyCoordinatorTests
{
    private const int Animal = 10;
    private const int First = 20;
    private const int Second = 30;
    private static readonly HuntingConfig Config = new() { RallyTimeoutTicks = 600 };

    internal static void Run()
    {
        WaitsForAllAssignedHunters();
        ReleasesAtTimeoutAfterFirstArrival();
        RelocatingRallyKeepsTheOriginalTimeout();
        RetaliationReleasesHuntersImmediately();
        InterruptedMemberReleasesRemainingHunters();
        RejectsUnassignedHunters();
        ClearsTransientParties();
    }

    private static void WaitsForAllAssignedHunters()
    {
        HuntingPartyCoordinator coordinator = CreateParty();
        coordinator.NotifyMemberArrived(Animal, First, 100, Config);
        coordinator.NotifyMemberArrived(Animal, First, 110, Config);
        Require(coordinator.TryGetParty(Animal, out var party) && party.Phase == PartyPhase.Rallying,
            "A repeated arrival must not release the party while another assigned hunter is en route");

        coordinator.NotifyMemberArrived(Animal, Second, 120, Config);
        Require(coordinator.ShouldEngage(Animal, 120, Config, false) && party!.Phase == PartyPhase.Engaging,
            "The last assigned member to arrive must release the whole party");
    }

    private static void ReleasesAtTimeoutAfterFirstArrival()
    {
        HuntingPartyCoordinator coordinator = CreateParty();
        Require(!coordinator.ShouldEngage(Animal, 800, Config, false),
            "A party with nobody at the rally point must not engage on a rally timeout");
        coordinator.NotifyMemberArrived(Animal, First, 800, Config);
        Require(!coordinator.ShouldEngage(Animal, 1399, Config, false),
            "Arrived hunters must wait through the tick before the rally timeout");
        Require(coordinator.ShouldEngage(Animal, 1400, Config, false)
            && coordinator.TryGetParty(Animal, out var party) && party.Phase == PartyPhase.Engaging,
            "Arrived hunters must be released at the first tick of the configured timeout");
    }

    private static void RetaliationReleasesHuntersImmediately()
    {
        HuntingPartyCoordinator coordinator = CreateParty();
        coordinator.NotifyMemberArrived(Animal, First, 100, Config);
        coordinator.OnTargetAggroed(Animal);
        Require(coordinator.ShouldEngage(Animal, 100, Config, false),
            "A retaliation notification must end an in-progress rally immediately");

        coordinator = CreateParty();
        Require(coordinator.ShouldEngage(Animal, 10, Config, true)
            && coordinator.ShouldEngage(Animal, 11, Config, false),
            "Observing a hostile target must release a forming party and keep it engaged");
    }

    private static void RelocatingRallyKeepsTheOriginalTimeout()
    {
        HuntingPartyCoordinator coordinator = CreateParty(First, Second, 40);
        coordinator.NotifyMemberArrived(Animal, First, 100, Config);
        coordinator.NotifyMemberArrived(Animal, Second, 150, Config);
        GridPoint destination = new(5, 3);
        coordinator.UpdateRallyCell(Animal, destination, id => id == Second);

        Require(coordinator.TryGetParty(Animal, out var party) && party.RallyCell == destination
            && party.RallyStartTick == 100 && party.ArrivedHunterIds.SetEquals(new[] { Second }),
            "Relocation updates the rally cell and drops stale arrivals while keeping the original rally clock");
        Require(!coordinator.ShouldEngage(Animal, 699, Config, false)
            && coordinator.ShouldEngage(Animal, 700, Config, false),
            "Relocation preserves the original engagement timeout");
    }

    private static void InterruptedMemberReleasesRemainingHunters()
    {
        HuntingPartyCoordinator coordinator = CreateParty(First, Second, 40);
        coordinator.NotifyMemberArrived(Animal, First, 100, Config);
        coordinator.NotifyMemberArrived(Animal, 40, 100, Config);
        coordinator.RemoveMember(Animal, 40, 110, Config);
        Require(!coordinator.ShouldEngage(Animal, 110, Config, false),
            "Removing an arrived member must not count their arrival toward the remaining assignments");
        coordinator.RemoveMember(Animal, Second, 120, Config);
        Require(!coordinator.CanPawnJoinParty(Animal, Second) && coordinator.ShouldEngage(Animal, 120, Config, false),
            "Removing the interrupted hunter must release the remaining rallied member");

        coordinator.RemoveMember(Animal, First, 130, Config);
        Require(!coordinator.TryGetParty(Animal, out _), "The last member leaving must clean up the party");
    }

    private static void RejectsUnassignedHunters()
    {
        HuntingPartyCoordinator coordinator = CreateParty();
        Require(coordinator.CanPawnJoinParty(Animal, First) && !coordinator.CanPawnJoinParty(Animal, 99),
            "A hunt job must go only to an assigned hunter");
        coordinator.NotifyMemberArrived(Animal, 99, 10, Config);
        Require(!coordinator.ShouldEngage(Animal, 1000, Config, false),
            "An unassigned hunter's arrival must not start the rally clock");
    }

    private static void ClearsTransientParties()
    {
        HuntingPartyCoordinator coordinator = CreateParty();
        coordinator.OnTargetAggroed(Animal);
        coordinator.CreateOrUpdateParty(11, HuntOrderMode.Priority, new[] { First, Second }, new GridPoint(2, 3), 10);
        coordinator.ClearAll();
        Require(!coordinator.CanPawnJoinParty(Animal, First) && !coordinator.TryGetParty(11, out _),
            "Clearing transient state must remove all active claims");
        coordinator.CreateOrUpdateParty(Animal, HuntOrderMode.Auto, new[] { First, Second }, new GridPoint(2, 3), 100);
        Require(!coordinator.ShouldEngage(Animal, 100, Config, false),
            "Rebuilding the same hunt must start with a fresh rally");
    }

    private static HuntingPartyCoordinator CreateParty(params int[] members)
    {
        var coordinator = new HuntingPartyCoordinator();
        coordinator.CreateOrUpdateParty(Animal, HuntOrderMode.Auto, members.Length == 0 ? new[] { First, Second } : members,
            new GridPoint(2, 3), 0);
        return coordinator;
    }

    private static void Require(bool condition, string contract)
    {
        if (!condition)
            throw new InvalidOperationException(contract);
    }
}
