using System;
using OptimalHunting.Domain;

internal static class HuntOrderRegistryTests
{
    public static void Run()
    {
        ToggleReplacesDifferentOrdersAndCancelsTheSameOrder();
        ExternalDesignationsUseDefaultsAndPreserveExplicitOrders();
        ExternalRemovalClearsAnOrder();
        ManualCountsNormalizeAndPruneKeepsValidOrders();
    }

    private static void ToggleReplacesDifferentOrdersAndCancelsTheSameOrder()
    {
        var registry = new HuntOrderRegistry();
        Check(registry.ToggleOrder(1, HuntOrderMode.Solo), "Solo activates on the first click.");
        Check(registry.ToggleOrder(1, HuntOrderMode.Auto), "Auto replaces Solo.");
        ExpectOrder(registry, 1, HuntOrderMode.Auto);
        Check(registry.ToggleOrder(1, HuntOrderMode.ManualCount, 3), "Manual count replaces Auto.");
        ExpectOrder(registry, 1, HuntOrderMode.ManualCount, 3);
        Check(registry.ToggleOrder(1, HuntOrderMode.ManualCount, 4), "Changing the count keeps the hunt active.");
        ExpectOrder(registry, 1, HuntOrderMode.ManualCount, 4);
        Check(registry.ToggleOrder(1, HuntOrderMode.Priority), "Priority replaces a manual count.");
        ExpectOrder(registry, 1, HuntOrderMode.Priority);
        Check(!registry.ToggleOrder(1, HuntOrderMode.Priority), "Clicking Priority again cancels it.");
        Check(!registry.TryGetOrder(1, out _), "The cancelled animal has no order.");
    }

    private static void ExternalDesignationsUseDefaultsAndPreserveExplicitOrders()
    {
        var registry = new HuntOrderRegistry();
        registry.OnExternalHuntDesignated(1, DefaultHuntMode.AutoHunt);
        registry.OnExternalHuntDesignated(2, DefaultHuntMode.SoloHunt);
        registry.SetOrder(3, HuntOrderMode.Priority);
        registry.SetOrder(4, HuntOrderMode.ManualCount, 4);
        registry.OnExternalHuntDesignated(3, DefaultHuntMode.SoloHunt);
        registry.OnExternalHuntDesignated(4, DefaultHuntMode.AutoHunt);

        ExpectOrder(registry, 1, HuntOrderMode.Auto);
        ExpectOrder(registry, 2, HuntOrderMode.Solo);
        ExpectOrder(registry, 3, HuntOrderMode.Priority);
        ExpectOrder(registry, 4, HuntOrderMode.ManualCount, 4);
    }

    private static void ExternalRemovalClearsAnOrder()
    {
        var registry = new HuntOrderRegistry();
        registry.SetOrder(1, HuntOrderMode.ManualCount, 3);
        registry.OnExternalHuntRemoved(1);
        Check(!registry.TryGetOrder(1, out _), "Removing the vanilla designation clears a manual order.");
        registry.OnExternalHuntDesignated(1, DefaultHuntMode.SoloHunt);
        ExpectOrder(registry, 1, HuntOrderMode.Solo);
    }

    private static void ManualCountsNormalizeAndPruneKeepsValidOrders()
    {
        var registry = new HuntOrderRegistry();
        registry.SetOrder(1, HuntOrderMode.ManualCount, 0);
        registry.SetOrder(2, HuntOrderMode.ManualCount, -2);
        registry.SetOrder(3, HuntOrderMode.Auto, 5);
        registry.SetOrder(4, HuntOrderMode.ManualCount);
        ExpectOrder(registry, 1, HuntOrderMode.ManualCount, 1);
        ExpectOrder(registry, 2, HuntOrderMode.ManualCount, 1);
        ExpectOrder(registry, 3, HuntOrderMode.Auto);
        ExpectOrder(registry, 4, HuntOrderMode.ManualCount, 1);
        Check(!registry.ToggleOrder(2, HuntOrderMode.ManualCount, 1), "Equivalent normalized counts cancel.");

        registry.Prune(id => id == 3);
        var remaining = registry.SnapshotAll();
        Check(remaining.Count == 1 && remaining[0] == new HuntOrder(3, HuntOrderMode.Auto),
            "Pruning removes all stale animals and preserves the active order.");
    }

    private static void ExpectOrder(HuntOrderRegistry registry, int id, HuntOrderMode mode, int? count = null)
    {
        Check(registry.TryGetOrder(id, out HuntOrder? order) && order.Mode == mode && order.RequestedHunterCount == count,
            $"Animal {id} has order {mode} with hunter count {count?.ToString() ?? "unset"}.");
    }

    private static void Check(bool condition, string contract)
    {
        if (!condition)
            throw new InvalidOperationException(contract);
    }
}
