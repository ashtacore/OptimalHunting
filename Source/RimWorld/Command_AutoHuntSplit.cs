using System.Collections.Generic;
using OptimalHunting.Domain;
using UnityEngine;
using Verse;

namespace OptimalHunting;

internal sealed class Command_AutoHuntSplit : Command
{
    private static readonly int[] HunterCounts = { 2, 3, 4, 5, 6, 7, 8 };
    private readonly Pawn animal;
    private readonly HuntingOrderMapComponent component;
    private bool active;
    private int? displayedCount;

    public Command_AutoHuntSplit(Pawn animal, HuntingOrderMapComponent component)
    {
        this.animal = animal;
        this.component = component;
        defaultLabel = "Auto Hunt";
        defaultDesc = "Mark this animal for a risk-based hunt. Open the arrow or right-click to choose a hunter count.";
        icon = HuntingGizmoPatches.HuntIcon;
        Order = 1f;

        if (component.TryGetOrder(animal, out HuntOrder? order))
        {
            active = order.Mode is HuntOrderMode.Auto or HuntOrderMode.ManualCount;
            displayedCount = order.RequestedHunterCount;
        }
    }

    public override string Label => displayedCount is int count ? $"Auto Hunt ({count})" : defaultLabel;

    public override bool GroupsWith(Gizmo other) => other is Command_AutoHuntSplit;

    public override void MergeWith(Gizmo other)
    {
        if (other is Command_AutoHuntSplit split)
        {
            active &= split.active;
            if (displayedCount != split.displayedCount)
                displayedCount = null;
        }
    }

    public override bool InheritInteractionsFrom(Gizmo other) => false;

    public override bool InheritFloatMenuInteractionsFrom(Gizmo other) => other is Command_AutoHuntSplit;

    public override void ProcessGroupInput(Event ev, List<Gizmo> group)
    {
        bool cancel = true;
        foreach (Gizmo gizmo in group)
        {
            if (gizmo is Command_AutoHuntSplit split && !split.Disabled
                && (!split.component.TryGetOrder(split.animal, out HuntOrder? order) || order.Mode != HuntOrderMode.Auto))
            {
                cancel = false;
                break;
            }
        }

        foreach (Gizmo gizmo in group)
        {
            if (gizmo is not Command_AutoHuntSplit split || split.Disabled)
                continue;

            if (cancel)
                split.component.CancelOrder(split.animal);
            else if (!split.component.TryGetOrder(split.animal, out HuntOrder? order) || order.Mode != HuntOrderMode.Auto)
                split.component.SetOrder(split.animal, HuntOrderMode.Auto);
        }
    }

    public override IEnumerable<FloatMenuOption> RightClickFloatMenuOptions
    {
        get
        {
            yield return new FloatMenuOption("Auto (risk formula)", () => component.SetOrder(animal, HuntOrderMode.Auto));
            foreach (int count in HunterCounts)
                yield return new FloatMenuOption($"{count} hunters", () => component.SetOrder(animal, HuntOrderMode.ManualCount, count));
            yield return new FloatMenuOption("Cancel hunt", () => component.CancelOrder(animal));
        }
    }

    public override GizmoResult GizmoOnGUI(Vector2 topLeft, float maxWidth, GizmoRenderParms parms)
    {
        float right = topLeft.x + GetWidth(maxWidth);
        var indicator = new Rect(right - 24f, topLeft.y, 24f, 24f);
        var chevron = new Rect(right - 24f, topLeft.y + 24f, 24f, 22f);
        Event? current = Event.current;
        bool splitClick = current != null && current.isMouse && current.button == 0 && Mouse.IsOver(chevron);
        Color color = GUI.color;
        GameFont font = Text.Font;
        TextAnchor anchor = Text.Anchor;
        try
        {
            GizmoResult result = base.GizmoOnGUI(topLeft, maxWidth, parms);
            if (current?.type == EventType.Repaint)
            {
                GUI.color = Color.white;
                GUI.DrawTexture(indicator, active ? Widgets.CheckboxOnTex : Widgets.CheckboxOffTex);
                Widgets.DrawBoxSolid(chevron, Mouse.IsOver(chevron)
                    ? new Color(0.32f, 0.36f, 0.4f, 1f) : new Color(0.15f, 0.17f, 0.2f, 1f));
                Text.Font = GameFont.Small;
                Text.Anchor = TextAnchor.MiddleCenter;
                Widgets.Label(chevron, "▾");
            }

            // Route the left-click split region through the grid's normal grouped menu handling.
            return splitClick && !Disabled && result.State == GizmoState.Interacted
                ? new GizmoResult(GizmoState.OpenedFloatMenu, result.InteractEvent)
                : result;
        }
        finally
        {
            GUI.color = color;
            Text.Font = font;
            Text.Anchor = anchor;
        }
    }
}
