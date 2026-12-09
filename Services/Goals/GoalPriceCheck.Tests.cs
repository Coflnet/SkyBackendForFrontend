using System;
using System.Collections.Generic;
using System.Linq;
using AwesomeAssertions;
using Coflnet.Sky.Crafts.Client.Model;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared.Goals;

/// <summary>
/// Replays the Soulflow Engine goal of 2026-12-09: planned while the Null Sphere buy side was wiped (3.1 per unit),
/// which made crafting Null Ovoid look cheaper than buying it; minutes later the top buy order was back at 200.
/// </summary>
public class GoalPriceCheckTests
{
    private static readonly DateTime Now = new(2026, 12, 9, 0, 52, 0, DateTimeKind.Utc);

    private static (Goal goal, GoalStep ovoid, GoalStep spheres, GoalStep atoms) SoulflowGoal()
    {
        var spheres = new GoalStep { Kind = StepKind.BuyOrder, ItemTag = "NULL_SPHERE", Quantity = 8192, UnitPrice = 3.12 };
        var obsidian = new GoalStep { Kind = StepKind.InstaBuy, ItemTag = "ENCHANTED_OBSIDIAN", Quantity = 2048, UnitPrice = 2700.7 };
        var ovoid = new GoalStep { Kind = StepKind.Craft, ItemTag = "NULL_OVOID", Quantity = 64, Children = { spheres, obsidian } };
        var atoms = new GoalStep { Kind = StepKind.BuyOrder, ItemTag = "NULL_ATOM", Quantity = 2, UnitPrice = 39600.8 };
        var root = new GoalStep { Kind = StepKind.Craft, ItemTag = "SOULFLOW_ENGINE", Quantity = 1, Children = { ovoid, atoms } };
        return (new Goal { Id = "g1", Title = "Soulflow Engine", RootItemTag = "SOULFLOW_ENGINE", Quantity = 1, Root = root }, ovoid, spheres, atoms);
    }

    private static GoalProgress Evaluate(Goal goal, Dictionary<string, long> counts = null)
        => GoalProgressEvaluator.Evaluate(goal, counts ?? new(), new Dictionary<string, long>(), new HashSet<string>(), Now);

    private static CraftAcquisitionPlan Node(string tag, long qty, string method, double craft, double buy, params CraftAcquisitionPlan[] ingredients)
        => new(itemId: tag, quantity: qty, method: method, craftCost: craft, craftEnough: craft > 0, directBuyCost: buy, directBuyEnough: buy > 0,
            cost: Math.Min(craft > 0 ? craft : double.MaxValue, buy), ingredients: ingredients.ToList(), purchases: new());

    private static double? Top(string tag) => tag switch { "NULL_SPHERE" => 200.2, "NULL_ATOM" => 33000.5, _ => null };

    [Test]
    public void FlagsTheBuyOrderWhosePriceRecovered()
    {
        var (goal, _, spheres, _) = SoulflowGoal();

        var recovered = GoalPriceCheck.RecoveredPurchases(goal, Evaluate(goal), Top);

        // Null Atom's top order is below its planned price, only the spheres recovered
        recovered.Should().ContainSingle().Which.Should().Be(new GoalPriceCheck.RecoveredPurchase(spheres, 3.12, 200.2, false));
    }

    [Test]
    public void OrderedStepsAskToCancelTheOrder()
    {
        var (goal, _, spheres, _) = SoulflowGoal();
        spheres.OrderedAt = Now.AddMinutes(-1);

        var recovered = GoalPriceCheck.RecoveredPurchases(goal, Evaluate(goal), Top);
        var line = GoalPriceCheck.Lines(goal, [], recovered, t => t == "NULL_SPHERE" ? "Null Sphere" : t).Single();

        line.Text.Should().Be("§c⚠ Null Sphere recovered §7(planned 3.12, now 200), cancel your order and replan?");
        line.OnClick.Should().Be("/cofl goal replan g1");
        line.Hover.Should().Contain("Manage Orders");
    }

    [Test]
    public void SmallMovesAndDoneStepsAreNotFlagged()
    {
        var (goal, _, spheres, _) = SoulflowGoal();
        GoalPriceCheck.RecoveredPurchases(goal, Evaluate(goal), _ => 4.6).Should().BeEmpty("4.6 is below 1.5x the planned 3.12");

        var bought = Evaluate(goal, new() { ["NULL_SPHERE"] = 8192 });
        GoalPriceCheck.RecoveredPurchases(goal, bought, Top).Should().BeEmpty("the spheres are already in the inventory");
    }

    [Test]
    public void BazaarFlipsAreSkipped()
    {
        var (goal, _, _, _) = SoulflowGoal();
        goal.BazaarFlip = new();
        GoalPriceCheck.RecoveredPurchases(goal, Evaluate(goal), Top).Should().BeEmpty();
        GoalPriceCheck.PlanRoot(goal).Should().BeNull();
    }

    [Test]
    public void FlagsTheCraftThatNoLongerPays()
    {
        var (goal, ovoid, _, _) = SoulflowGoal();
        // fresh plan with recovered spheres: crafting 64 Null Ovoid costs 8.8m, ordering them 7.68m
        var fresh = Node("SOULFLOW_ENGINE", 1, "craft", 18_900_000, 60_000_000,
            Node("NULL_OVOID", 64, "buy", 8_800_000, 7_680_000),
            Node("NULL_ATOM", 2, "buy", 0, 79_200));

        var losing = GoalPriceCheck.LosingCrafts(goal, Evaluate(goal), fresh);

        losing.Should().ContainSingle().Which.Should().Be(new GoalPriceCheck.LosingCraft(ovoid, 8_800_000, 7_680_000));
        GoalPriceCheck.Lines(goal, losing, [], t => t == "NULL_OVOID" ? "Null Ovoid" : t).Single().Text
            .Should().Be("§c⚠ Crafting Null Ovoid no longer pays §7(buy 7.68m, craft 8.8m)");
    }

    [Test]
    public void CraftsWithinTheMarginAreKept()
    {
        var (goal, _, _, _) = SoulflowGoal();
        // today's numbers: 8.0m craft vs 8.1m buy, crafting is still fine
        var fresh = Node("SOULFLOW_ENGINE", 1, "craft", 18_900_000, 60_000_000, Node("NULL_OVOID", 64, "craft", 8_000_000, 8_100_000));

        GoalPriceCheck.LosingCrafts(goal, Evaluate(goal), fresh).Should().BeEmpty();
    }

    [Test]
    public void SellGoalsCheckTheCraftBelowTheSellStep()
    {
        var (goal, _, _, _) = SoulflowGoal();
        var craft = goal.Root;
        goal.Root = new GoalStep { Kind = StepKind.Sell, ItemTag = "SOULFLOW_ENGINE", Quantity = 1, Children = { craft } };

        GoalPriceCheck.PlanRoot(goal).Should().BeSameAs(craft);
    }

    [Test]
    public void WarningsFollowTheSteps()
    {
        var (goal, _, spheres, _) = SoulflowGoal();
        var progress = Evaluate(goal);
        var warnings = GoalPriceCheck.Lines(goal, [], GoalPriceCheck.RecoveredPurchases(goal, progress, Top), t => t);

        var dto = GoalHud.BuildDisplay(new GoalList { Goals = { goal }, FocusId = goal.Id }, new Dictionary<string, GoalProgress> { [goal.Id] = progress },
            true, t => t, t => t, new Dictionary<string, AuctionOffer>(), null, Now, warnings);

        dto.StepLines()[0].Text.Should().NotContain("⚠", "the first step stays the line the mod expects to be clicked");
        dto.StepLines().Last().Text.Should().StartWith("§c⚠ NULL_SPHERE recovered");
    }

    [Test]
    public void AtMostThreeWarnings()
    {
        var (goal, ovoid, spheres, _) = SoulflowGoal();
        var crafts = Enumerable.Repeat(new GoalPriceCheck.LosingCraft(ovoid, 2, 1), 2);
        var purchases = Enumerable.Repeat(new GoalPriceCheck.RecoveredPurchase(spheres, 1, 2, false), 2);

        GoalPriceCheck.Lines(goal, crafts, purchases, t => t).Should().HaveCount(GoalPriceCheck.MaxWarnings);
    }

    /// <summary>The goal asked for the root to be crafted, buying it being cheaper is no reason to warn.</summary>
    [Test]
    public void TheRootCraftIsNotJudged()
    {
        var (goal, _, _, _) = SoulflowGoal();
        var fresh = Node("SOULFLOW_ENGINE", 1, "craft", 10_000_000, 5_000_000, Node("NULL_OVOID", 64, "craft", 8_000_000, 8_100_000));

        GoalPriceCheck.LosingCrafts(goal, Evaluate(goal), fresh).Should().BeEmpty();
    }

    /// <summary>The spheres filled at 3.1 and are in the inventory: the cheap part is bought, crafting the ovoid is fine.</summary>
    [Test]
    public void BoughtIngredientsKeepTheCraft()
    {
        var (goal, _, _, _) = SoulflowGoal();
        var fresh = Node("SOULFLOW_ENGINE", 1, "craft", 18_900_000, 60_000_000, Node("NULL_OVOID", 64, "buy", 8_800_000, 7_680_000));

        GoalPriceCheck.LosingCrafts(goal, Evaluate(goal, new() { ["NULL_SPHERE"] = 8192 }), fresh).Should().BeEmpty();
    }

    /// <summary>Null Ovoid is crafted at two places of the tree, it is reported once.</summary>
    [Test]
    public void AnItemIsReportedOnce()
    {
        var (goal, _, _, _) = SoulflowGoal();
        var spheres = new GoalStep { Kind = StepKind.BuyOrder, ItemTag = "NULL_SPHERE", Quantity = 3072, UnitPrice = 3.12 };
        goal.Root.Children.Add(new GoalStep { Kind = StepKind.Craft, ItemTag = "NULL_OVOID", Quantity = 24, Children = { spheres } });
        var fresh = Node("SOULFLOW_ENGINE", 1, "craft", 18_900_000, 60_000_000,
            Node("NULL_OVOID", 64, "buy", 8_800_000, 7_680_000), Node("NULL_OVOID", 24, "buy", 3_300_000, 2_880_000));

        GoalPriceCheck.LosingCrafts(goal, Evaluate(goal), fresh).Should().ContainSingle();
        GoalPriceCheck.RecoveredPurchases(goal, Evaluate(goal), Top).Should().ContainSingle();
    }

    /// <summary>
    /// Today's market: spheres are far above the planned 3.12, but the fresh plan still finds crafting Null Ovoid worth it
    /// (8.0m against 8.1m), so the recovered price is no reason to cancel. Without a fresh plan the purchase is flagged.
    /// </summary>
    [Test]
    public void APurchaseBelowACraftThatStillPaysIsNotFlagged()
    {
        var (goal, _, _, _) = SoulflowGoal();
        var fresh = Node("SOULFLOW_ENGINE", 1, "craft", 18_900_000, 60_000_000, Node("NULL_OVOID", 64, "craft", 8_000_000, 8_100_000));

        GoalPriceCheck.RecoveredPurchases(goal, Evaluate(goal), Top, fresh).Should().BeEmpty();
        GoalPriceCheck.RecoveredPurchases(goal, Evaluate(goal), Top).Should().ContainSingle();
    }
}
