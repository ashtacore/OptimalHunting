using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace OptimalHunting.Domain;

public enum PartyPhase { Forming, Rallying, Engaging, Completed, Cancelled }

public sealed class HuntingPartySnapshot
{
    private readonly List<int> assigned;
    private readonly HashSet<int> arrived = new();

    internal HuntingPartySnapshot(int animalId, HuntOrderMode mode, IReadOnlyList<int> hunterIds, GridPoint rallyCell)
    {
        AnimalId = animalId;
        Mode = mode;
        RallyCell = rallyCell;
        assigned = hunterIds.Distinct().ToList();
        AssignedHunterIds = assigned.AsReadOnly();
    }

    public int AnimalId { get; }
    public HuntOrderMode Mode { get; }
    public IReadOnlyList<int> AssignedHunterIds { get; }
    public IReadOnlySet<int> ArrivedHunterIds => arrived;
    public GridPoint RallyCell { get; internal set; }
    public int? RallyStartTick { get; internal set; }
    public PartyPhase Phase { get; internal set; } = PartyPhase.Forming;

    internal void Arrive(int pawnId) => arrived.Add(pawnId);

    internal void RevalidateArrivals(Predicate<int>? isStillAtRally)
    {
        if (isStillAtRally == null)
            arrived.Clear();
        else
            arrived.RemoveWhere(id => !isStillAtRally(id));
    }

    internal bool Remove(int pawnId)
    {
        arrived.Remove(pawnId);
        return assigned.Remove(pawnId);
    }
}

public sealed class HuntingPartyCoordinator
{
    private readonly Dictionary<int, HuntingPartySnapshot> parties = new();

    public void CreateOrUpdateParty(int animalId, HuntOrderMode mode, IReadOnlyList<int> assignedHunterIds,
        GridPoint rallyCell, int currentTick)
    {
        if (assignedHunterIds.Count == 0)
        {
            ClearParty(animalId);
            return;
        }

        if (TryGetParty(animalId, out HuntingPartySnapshot? current)
            && current.Mode == mode && current.RallyCell == rallyCell
            && current.AssignedHunterIds.SequenceEqual(assignedHunterIds))
        {
            return;
        }

        ClearParty(animalId);
        parties[animalId] = new HuntingPartySnapshot(animalId, mode, assignedHunterIds, rallyCell);
    }

    public bool TryGetParty(int animalId, [NotNullWhen(true)] out HuntingPartySnapshot? party) =>
        parties.TryGetValue(animalId, out party);

    public bool CanPawnJoinParty(int animalId, int pawnId) =>
        TryGetParty(animalId, out HuntingPartySnapshot? party) && party.AssignedHunterIds.Contains(pawnId);

    public void UpdateRallyCell(int animalId, GridPoint newRallyCell, Predicate<int>? isStillAtRally = null)
    {
        if (!TryGetParty(animalId, out HuntingPartySnapshot? party)
            || party.Phase is not (PartyPhase.Forming or PartyPhase.Rallying) || party.RallyCell == newRallyCell)
            return;

        party.RallyCell = newRallyCell;
        party.RevalidateArrivals(isStillAtRally);
    }

    public void NotifyMemberArrived(int animalId, int pawnId, int currentTick, HuntingConfig config)
    {
        if (!TryGetParty(animalId, out HuntingPartySnapshot? party) || !CanPawnJoinParty(animalId, pawnId))
            return;

        party.Arrive(pawnId);
        party.RallyStartTick ??= currentTick;
        if (party.Phase == PartyPhase.Forming)
            party.Phase = PartyPhase.Rallying;

        if (party.ArrivedHunterIds.Count == party.AssignedHunterIds.Count)
            party.Phase = PartyPhase.Engaging;

        ShouldEngage(animalId, currentTick, config, false);
    }

    public bool ShouldEngage(int animalId, int currentTick, HuntingConfig config, bool targetIsHostileOrManhunter)
    {
        if (!TryGetParty(animalId, out HuntingPartySnapshot? party))
            return false;

        if (targetIsHostileOrManhunter || (party.ArrivedHunterIds.Count > 0 && party.RallyStartTick is int start
            && currentTick - start >= config.Normalized().RallyTimeoutTicks))
        {
            party.Phase = PartyPhase.Engaging;
        }

        return party.Phase == PartyPhase.Engaging;
    }

    public void RemoveMember(int animalId, int pawnId, int currentTick, HuntingConfig config)
    {
        if (!TryGetParty(animalId, out HuntingPartySnapshot? party) || !party.Remove(pawnId))
            return;

        if (party.AssignedHunterIds.Count == 0)
        {
            ClearParty(animalId);
            return;
        }

        if (party.ArrivedHunterIds.Count == party.AssignedHunterIds.Count)
            party.Phase = PartyPhase.Engaging;

        ShouldEngage(animalId, currentTick, config, false);
    }

    public void OnTargetAggroed(int animalId)
    {
        if (TryGetParty(animalId, out HuntingPartySnapshot? party))
            party.Phase = PartyPhase.Engaging;
    }

    public void ClearParty(int animalId)
    {
        if (parties.Remove(animalId, out HuntingPartySnapshot? party))
            party.Phase = PartyPhase.Cancelled;
    }

    public void ClearAll()
    {
        foreach (HuntingPartySnapshot party in parties.Values)
            party.Phase = PartyPhase.Cancelled;
        parties.Clear();
    }
}
