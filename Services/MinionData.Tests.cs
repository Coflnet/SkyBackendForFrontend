using System.Linq;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

/// <summary>
/// Guards the shipped minion table against the ways it has actually gone wrong: silently trailing the
/// live game, losing a recipe step, and carrying scraped footnotes as if they were ingredients.
/// </summary>
public class MinionDataTests
{
    /// <summary>Generator families in Hypixel's item catalog for SkyBlock 0.28.</summary>
    private static readonly string[] LiveMinions =
    {
        "Acacia", "Birch", "Blaze", "Cactus", "Carrot", "Cave Spider", "Chicken", "Clay", "Coal",
        "Cobblestone", "Cocoa Beans", "Cod", "Copper", "Cow", "Creeper", "Dark Oak", "Diamond", "Emerald",
        "End Stone", "Enderman", "Flower", "Ghast", "Glowstone", "Gold", "Gravel", "Hard Stone",
        "Ice", "Inferno", "Iron", "Jungle", "Lapis", "Lily Pad", "Magma Cube", "Melon", "Mithril", "Mushroom",
        "Mycelium", "Nether Wart", "Oak", "Obsidian", "Pig", "Potato", "Pufferfish", "Pumpkin", "Quartz",
        "Rabbit", "Red Sand", "Redstone", "Revenant", "Salmon", "Sand", "Sheep", "Skeleton", "Slime", "Snow",
        "Spider", "Sponge", "Spruce", "Squid", "Sugar Cane", "Sunflower", "Sven", "Tarantula", "Tropical Fish",
        "Vampire", "Voidling", "Wheat", "Zombie"
    };

    /// <summary>Names an upgrade step may carry that are deliberately not market items.</summary>
    private static readonly string[] NonMarketRequirements = { "Coins", "Pelts", "North Stars", "Dark Auction purchase" };

    private static readonly string[] Categories = { "Farming", "Mining", "Combat", "Slayer", "Foraging", "Fishing" };

    private static MinionService Service() => new();

    [Test]
    public void TheTableCoversEveryLiveMinion()
    {
        var known = Service().MinionData.Keys.ToHashSet();

        var absent = LiveMinions.Where(m => !known.Contains($"{m} Minion")).ToArray();

        absent.Should().BeEmpty();
    }

    [Test]
    public void NoMinionInTheTableHasLeftTheGame()
    {
        var live = LiveMinions.Select(m => $"{m} Minion").ToHashSet();

        Service().MinionData.Keys.Where(name => !live.Contains(name)).Should().BeEmpty();
    }

    [Test]
    public void EveryMinionCarriesACategory()
    {
        foreach (var minion in Service().MinionData.Values)
            Categories.Should().Contain(minion.Type, $"{minion.Name} needs a category for pet and upgrade rules");
    }

    [Test]
    public void SpeedAndStorageAreGivenForTheSameTiers()
    {
        foreach (var minion in Service().MinionData.Values)
            minion.Storage.Count.Should().Be(minion.TierDelay.Count, $"{minion.Name} tiers must line up");
    }

    /// <summary>
    /// An upgrade step per tier, with step zero being the tier I craft. Vampire once carried an empty
    /// step zero, which shifted every tier onto the price of the one below it.
    /// </summary>
    [Test]
    public void RecipeStepsLineUpWithTiers()
    {
        foreach (var minion in Service().MinionData.Values)
        {
            minion.Upgrade.Count.Should().Be(minion.TierDelay.Count, minion.Name);
            minion.Upgrade.FirstOrDefault().Should().NotBeEmpty($"{minion.Name} tier I needs a recipe");
        }
    }

    [TestCase("Tarantula Minion", 8, "GENERATOR_UPGRADE_STONE_TARANTULA_12")]
    [TestCase("Clay Minion", 14, "GENERATOR_UPGRADE_STONE_CLAY_12")]
    [TestCase("Cod Minion", 15, "GENERATOR_UPGRADE_STONE_FISHING_12")]
    [TestCase("Sven Minion", 8, "GENERATOR_UPGRADE_STONE_SVEN_12")]
    [TestCase("Oak Minion", 23, "GENERATOR_UPGRADE_STONE_OAK_12")]
    [TestCase("Lily Pad Minion", 15, "GENERATOR_UPGRADE_STONE_LILY_PAD_12")]
    [TestCase("Sunflower Minion", 13, "COMPACTED_SUNFLOWER")]
    public void TierTwelveUsesItsOwnRecipe(string name, double delay, string ingredient)
    {
        var minion = Service().MinionData[name];

        minion.TierDelay[11].Should().Be(delay);
        minion.Storage[11].Should().Be(960);
        minion.Upgrade[11].Should().ContainSingle(cost => cost.Tag == ingredient);
    }

    [TestCase("Hard Stone", 10, "CONCENTRATED_STONE", 4)]
    [TestCase("Cow", 11, "ENCHANTED_LEATHER", 512)]
    [TestCase("Rabbit", 11, "ENCHANTED_COOKED_RABBIT", 8)]
    [TestCase("Wheat", 12, "ENCHANTED_WHEAT", 1024)]
    [TestCase("Sunflower", 5, "ENCHANTED_SUNFLOWER", 8)]
    [TestCase("Sven", 10, "GOLDEN_TOOTH", 224)]
    [TestCase("Sven", 10, "ENCHANTED_GOLD", 480)]
    public void UpgradeUsesCurrentIngredients(string name, int tier, string tag, int quantity)
        => Service().MinionData[name + " Minion"].Upgrade[tier - 1]
            .Should().ContainSingle(cost => cost.Tag == tag && cost.Quanity == quantity);

    [Test]
    public void EveryProductResolvesToAnItemTag()
    {
        foreach (var minion in Service().MinionData.Values)
            foreach (var product in minion.Products)
                product.Tag.Should().NotBeNullOrEmpty($"{minion.Name} produces {product.ItemName}");
    }

    [Test]
    public void SvenCarriesKnownOutputsWithoutAssumingTheirRates()
    {
        var products = Service().MinionData["Sven Minion"].Products;

        products.Select(p => p.Tag).Should().BeEquivalentTo(["LEATHER", "MUTTON", "GOLD_INGOT"]);
        products.Should().OnlyContain(p => p.PerTime == 0);
    }

    [TestCase("Chicken", "EGG")]
    [TestCase("Gravel", "FLINT")]
    [TestCase("Iron", "IRON_INGOT")]
    [TestCase("Gold", "GOLD_INGOT")]
    public void UpgradeOutputsAreExcludedFromTheBaseProductionTable(string minion, string tag)
        => Service().MinionData[minion + " Minion"].Products.Should().NotContain(p => p.Tag == tag);

    [Test]
    public void FlowersAccountForOneItemPerHarvest()
    {
        var products = Service().MinionData["Flower Minion"].Products;

        products.Should().HaveCount(13);
        products.Sum(p => p.PerTime).Should().BeApproximately(1, 1e-9);
    }

    /// <summary>
    /// An ingredient with no tag is worth nothing to the cost sum, so the only untagged names allowed
    /// are the ones that genuinely sit outside the coin economy and are reported to the caller.
    /// </summary>
    [Test]
    public void UntaggedIngredientsAreOnlyTheKnownNonMarketOnes()
    {
        var untagged = Service().MinionData.Values
            .SelectMany(m => m.Upgrade)
            .SelectMany(step => step)
            .Where(cost => string.IsNullOrEmpty(cost.Tag))
            .Select(cost => cost.Name)
            .Distinct()
            .ToArray();

        untagged.Should().BeSubsetOf(NonMarketRequirements,
            "anything else is a scraped footnote being counted as a free ingredient");
    }

    /// <summary>Storage never shrinks as a minion is upgraded, and speed never gets worse.</summary>
    [Test]
    public void HigherTiersAreNeverWorse()
    {
        foreach (var minion in Service().MinionData.Values)
        {
            minion.Storage.Should().BeInAscendingOrder($"{minion.Name} storage");
            minion.TierDelay.Should().BeInDescendingOrder($"{minion.Name} time between actions");
        }
    }
}
