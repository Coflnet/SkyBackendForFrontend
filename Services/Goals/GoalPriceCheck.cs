using System;
using System.Collections.Generic;
using System.Linq;
using Coflnet.Sky.Crafts.Client.Model;

namespace Coflnet.Sky.Commands.Shared.Goals;

/// <summary>
/// Notices when the prices a craft goal was planned with no longer hold. A goal stores its route (craft this, order
/// that) and the price of every order once; a market that moved since can turn the route into a loss, as on 2026-12-09
/// when Null Spheres were quoted at 3.1 while the buy side was wiped and recovered to 200 minutes later. Two checks:
/// <list type="bullet">
/// <item>a buy order step whose item now has a top buy order far above its planned price (live bazaar prices, no extra call)</item>
/// <item>a craft step that a fresh crafts plan finds clearly more expensive than buying the crafted item</item>
/// </list>
/// Both produce hud lines that offer to plan the goal again with current prices; bazaar orders can only be cancelled by the player.
/// </summary>
public static class GoalPriceCheck
{
    /// <summary>A buy order counts as recovered when the top buy order reaches this multiple of the planned price.</summary>
    public const double RecoveredFactor = 1.5;
    /// <summary>A craft step no longer pays when crafting costs more than this multiple of buying the item.</summary>
    public const double CraftLossFactor = 1.1;
    /// <summary>At most this many warning lines, the steps have to stay visible.</summary>
    public const int MaxWarnings = 3;

    /// <summary>A buy order step whose item got much more expensive than planned.</summary>
    public sealed record RecoveredPurchase(GoalStep Step, double Planned, double TopBuyOrder, bool Ordered);

    /// <summary>A craft step that now costs clearly more than buying the crafted item.</summary>
    public sealed record LosingCraft(GoalStep Step, double CraftCost, double BuyCost);

    /// <summary>
    /// Buy order steps not done yet (still to order or already ordered) whose current top buy order is at least
    /// <see cref="RecoveredFactor"/> times the planned price, every item once. With a fresh plan, a purchase below a craft
    /// the plan still finds worth crafting is not flagged: its price rose, but the route still pays and the price screen
    /// guide bids at the live top order anyway. Bazaar flips price their entry live and are skipped.
    /// </summary>
    /// <param name="goal">The goal to check</param>
    /// <param name="progress">Its evaluated progress</param>
    /// <param name="topBuyOrder">Current best buy order of an item, null or 0 when unknown</param>
    /// <param name="freshPlan">Fresh crafts plan of <see cref="PlanRoot"/>, null when there is none</param>
    public static List<RecoveredPurchase> RecoveredPurchases(Goal goal, GoalProgress progress, Func<string, double?> topBuyOrder,
        CraftAcquisitionPlan freshPlan = null)
    {
        var result = new List<RecoveredPurchase>();
        if (goal?.Root == null || goal.BazaarFlip != null || progress?.Status == null || topBuyOrder == null)
            return result;
        var root = PlanRoot(goal);
        var nodes = freshPlan == null ? null : Walk(freshPlan).ToList();
        foreach (var (step, craft) in WithParentCraft(goal.Root, null).Where(s => s.step.Kind == StepKind.BuyOrder && s.step.UnitPrice is > 0))
        {
            if (!progress.Status.TryGetValue(step.Id, out var status) || status is not (StepStatus.Todo or StepStatus.Ordered))
                continue;
            if (topBuyOrder(step.ItemTag) is not { } top || top < step.UnitPrice.Value * RecoveredFactor)
                continue;
            if (nodes != null && craft != null && craft != root && Match(nodes, craft) is { } node && !IsLosing(node, out _))
                continue;
            if (result.Any(r => r.Step.ItemTag == step.ItemTag))
                continue;
            result.Add(new RecoveredPurchase(step, step.UnitPrice.Value, top, status == StepStatus.Ordered));
        }
        return result;
    }

    /// <summary>
    /// The craft step a fresh plan for the goal is requested for: the root, or the craft below a sell root. Null for
    /// goals the crafts plan does not describe (forge goals, bazaar flips).
    /// </summary>
    public static GoalStep PlanRoot(Goal goal)
    {
        if (goal?.Root == null || goal.BazaarFlip != null)
            return null;
        var root = goal.Root.Kind == StepKind.Sell ? goal.Root.Children.FirstOrDefault() : goal.Root;
        return root?.Kind == StepKind.Craft ? root : null;
    }

    /// <summary>
    /// Craft steps below <see cref="PlanRoot"/> for which the fresh plan (requested for it) prices crafting above
    /// <see cref="CraftLossFactor"/> times buying. The root itself is not judged: the player asked for it to be crafted.
    /// Crafts already done or ready, and crafts with an ingredient purchase already done, are kept: the cheap part is
    /// bought, the remaining cost is less than the plan's craft cost. Plan nodes are matched by item and quantity, by item
    /// alone when that is unique; every item is reported once.
    /// </summary>
    public static List<LosingCraft> LosingCrafts(Goal goal, GoalProgress progress, CraftAcquisitionPlan freshPlan)
    {
        var result = new List<LosingCraft>();
        var root = PlanRoot(goal);
        if (root == null || freshPlan == null || progress?.Status == null)
            return result;
        var nodes = Walk(freshPlan).ToList();
        foreach (var step in Walk(root).Skip(1).Where(s => s.Kind == StepKind.Craft))
        {
            if (progress.Status.TryGetValue(step.Id, out var status) && status is StepStatus.Done or StepStatus.Ready)
                continue;
            if (Walk(step).Skip(1).Any(p => p.Kind != StepKind.Craft && progress.Status.GetValueOrDefault(p.Id) == StepStatus.Done))
                continue;
            if (result.Any(r => r.Step.ItemTag == step.ItemTag) || !IsLosing(Match(nodes, step), out var node))
                continue;
            result.Add(new LosingCraft(step, node.CraftCost, node.DirectBuyCost));
        }
        return result;
    }

    private static bool IsLosing(CraftAcquisitionPlan node, out CraftAcquisitionPlan losing)
    {
        losing = node;
        return node is { CraftEnough: true, DirectBuyEnough: true } && node.DirectBuyCost > 0 && node.CraftCost > node.DirectBuyCost * CraftLossFactor;
    }

    /// <summary>The hud lines of the findings, losing crafts first, at most <see cref="MaxWarnings"/>.</summary>
    public static List<ChatPartDto> Lines(Goal goal, IEnumerable<LosingCraft> crafts, IEnumerable<RecoveredPurchase> purchases,
        Func<string, string> nameLookup)
    {
        string Name(string tag) => nameLookup?.Invoke(tag) ?? tag;
        var replan = $"/cofl goal replan {goal.Id}";
        const string replanHover = "\n§eClick to plan this goal again with current prices §7(you confirm it in chat first).";
        var lines = new List<ChatPartDto>();
        foreach (var craft in crafts ?? [])
            lines.Add(new ChatPartDto
            {
                Text = $"§c⚠ Crafting {Name(craft.Step.ItemTag)} no longer pays §7(buy {GoalHud.ShortPrice(craft.BuyCost)}, craft {GoalHud.ShortPrice(craft.CraftCost)})",
                Hover = $"§7Prices changed since this goal was planned: buying {craft.Step.Quantity}x {Name(craft.Step.ItemTag)} now costs "
                    + $"{GoalHud.ShortPrice(craft.BuyCost)}, crafting it {GoalHud.ShortPrice(craft.CraftCost)}." + replanHover,
                OnClick = replan
            });
        foreach (var purchase in purchases ?? [])
        {
            var name = Name(purchase.Step.ItemTag);
            var action = purchase.Ordered ? "cancel your order and replan?" : "replan before ordering?";
            lines.Add(new ChatPartDto
            {
                Text = $"§c⚠ {name} recovered §7(planned {GoalHud.ShortPrice(purchase.Planned)}, now {GoalHud.ShortPrice(purchase.TopBuyOrder)}), {action}",
                Hover = $"§7This goal was planned with {name} at {GoalHud.ShortPrice(purchase.Planned)} per unit, the best buy order is now "
                    + $"{GoalHud.ShortPrice(purchase.TopBuyOrder)}. The route may no longer pay."
                    + (purchase.Ordered ? "\n§7Open buy orders are cancelled in /bz → Manage Orders." : "") + replanHover,
                OnClick = replan
            });
        }
        return lines.Take(MaxWarnings).ToList();
    }

    private static CraftAcquisitionPlan Match(List<CraftAcquisitionPlan> nodes, GoalStep step)
    {
        var sameItem = nodes.Where(n => n.ItemId == step.ItemTag).ToList();
        return sameItem.FirstOrDefault(n => n.Quantity == step.Quantity) ?? (sameItem.Count == 1 ? sameItem[0] : null);
    }

    /// <summary>Every step with the closest craft above it.</summary>
    private static IEnumerable<(GoalStep step, GoalStep craft)> WithParentCraft(GoalStep step, GoalStep craft)
    {
        yield return (step, craft);
        var below = step.Kind == StepKind.Craft ? step : craft;
        foreach (var child in step.Children ?? [])
            foreach (var nested in WithParentCraft(child, below))
                yield return nested;
    }

    private static IEnumerable<GoalStep> Walk(GoalStep step)
    {
        yield return step;
        foreach (var child in step.Children ?? [])
            foreach (var nested in Walk(child))
                yield return nested;
    }

    private static IEnumerable<CraftAcquisitionPlan> Walk(CraftAcquisitionPlan plan)
    {
        yield return plan;
        foreach (var child in plan.Ingredients ?? [])
            foreach (var nested in Walk(child))
                yield return nested;
    }
}
