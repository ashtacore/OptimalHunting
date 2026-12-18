using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;

namespace OptimalHunting.Domain;

public enum HuntOrderMode { Solo, Auto, ManualCount, Priority }

public sealed record HuntOrder
{
    public int AnimalId { get; }
    public HuntOrderMode Mode { get; }
    public int? RequestedHunterCount { get; }

    public HuntOrder(int animalId, HuntOrderMode mode, int? requestedHunterCount = null)
    {
        AnimalId = animalId;
        Mode = mode;
        RequestedHunterCount = mode == HuntOrderMode.ManualCount
            ? Math.Max(1, requestedHunterCount.GetValueOrDefault())
            : null;
    }
}

public sealed class HuntOrderRegistry
{
    private readonly Dictionary<int, HuntOrder> orders = new();

    public void SetOrder(int animalId, HuntOrderMode mode, int? requestedCount = null) =>
        orders[animalId] = new HuntOrder(animalId, mode, requestedCount);

    public bool ToggleOrder(int animalId, HuntOrderMode mode, int? requestedCount = null)
    {
        var next = new HuntOrder(animalId, mode, requestedCount);
        if (orders.TryGetValue(animalId, out HuntOrder? current) && current == next)
        {
            orders.Remove(animalId);
            return false;
        }

        orders[animalId] = next;
        return true;
    }

    public void OnExternalHuntDesignated(int animalId, DefaultHuntMode defaultMode)
    {
        if (!orders.ContainsKey(animalId))
        {
            SetOrder(animalId, defaultMode == DefaultHuntMode.SoloHunt ? HuntOrderMode.Solo : HuntOrderMode.Auto);
        }
    }

    public void OnExternalHuntRemoved(int animalId) => orders.Remove(animalId);

    public bool TryGetOrder(int animalId, [NotNullWhen(true)] out HuntOrder? order) =>
        orders.TryGetValue(animalId, out order);

    public void Prune(Func<int, bool> isValidAnimalId)
    {
        // Dictionary removal preserves its active enumerators on .NET 10.
        foreach (int animalId in orders.Keys)
        {
            if (!isValidAnimalId(animalId))
                orders.Remove(animalId);
        }
    }

    public IReadOnlyList<HuntOrder> SnapshotAll() => orders.Values.ToArray();
}
