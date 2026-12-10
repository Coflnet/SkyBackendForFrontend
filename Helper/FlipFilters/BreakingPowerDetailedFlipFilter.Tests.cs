using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Coflnet.Sky.Filter;
using Coflnet.Sky.Items.Client.Api;
using Coflnet.Sky.Items.Client.Model;
using Coflnet.Sky.Mayor.Client.Api;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

public class BreakingPowerDetailedFlipFilterTests
{
    private Mock<IItemsApi> items;
    private Mock<ILogger<FilterStateService>> logger;

    [SetUp]
    public void Setup()
    {
        DiHandler.OverrideService<ILogger<FlipFilters>, ILogger<FlipFilters>>(NullLogger<FlipFilters>.Instance);
        DiHandler.OverrideService<FilterEngine, FilterEngine>(new FilterEngine(new Mock<INBT>(MockBehavior.Strict).Object));
        items = new Mock<IItemsApi>();
        logger = new Mock<ILogger<FilterStateService>>();
        items.Setup(i => i.ItemsCategoryCategoryItemsGetAsync(ItemCategory.PICKAXE, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(["MITHRIL_PICKAXE", "TITANIUM_PICKAXE"]);
        items.Setup(i => i.ItemsCategoryCategoryItemsGetAsync(ItemCategory.DRILL, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync(["GEMSTONE_DRILL_1"]);
        items.Setup(i => i.ItemsCategoryCategoryItemsGetAsync(ItemCategory.GAUNTLET, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);
        SetLore(items, "MITHRIL_PICKAXE", "§8Breaking Power 5", "§7Mining Speed: §a+150");
        SetLore(items, "TITANIUM_PICKAXE", "§8Breaking Power 7");
        SetLore(items, "GEMSTONE_DRILL_1", "§7Damage: §c+20", "§8Breaking Power 8");
        var service = new FilterStateService(
            logger.Object,
            new Mock<IMayorApi>(MockBehavior.Strict).Object,
            items.Object);
        DiHandler.OverrideService<FilterStateService, FilterStateService>(service);
    }

    private static void SetLore(Mock<IItemsApi> items, string tag, params string[] lore)
    {
        items.Setup(i => i.ItemItemTagDescriptionsGetAsync(tag, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .ReturnsAsync([.. lore]);
    }

    private static FlipInstance Flip(string tag) => new()
    {
        MedianPrice = 10_000_000,
        Volume = 1,
        Auction = new SaveAuction { Tag = tag, StartingBid = 1_000_000, FlatenedNBT = new Dictionary<string, string>() },
        Context = new Dictionary<string, string>(),
        Finder = LowPricedAuction.FinderType.SNIPER_MEDIAN
    };

    [TestCase("MITHRIL_PICKAXE", true)]
    [TestCase("TITANIUM_PICKAXE", false)]
    [TestCase("GEMSTONE_DRILL_1", false)]
    [TestCase("ASPECT_OF_THE_END", true)]
    public void BreakingPowerFlipFilterBlocksToolsWithAtLeastTheValue(string tag, bool delivered)
    {
        var settings = new FlipSettings
        {
            MinProfit = 0,
            MinVolume = 0,
            BlackList = [new ListEntry { filter = new() { { "BreakingPower", "7" } } }]
        };

        var match = settings.MatchesSettings(Flip(tag));

        Assert.That(match.Item1, Is.EqualTo(delivered), match.Item2);
    }

    [Test]
    public void BreakingPowerWorksInTheActiveAuctionExplorer()
    {
        var service = new ActiveAuctionQueryService(null, DiHandler.GetService<FilterEngine>(), null, null);

        var matcher = service.GetMatcher(new() { { "BreakingPower", "7" } });

        Assert.That(matcher(new SaveAuction { Tag = "TITANIUM_PICKAXE" }), Is.True);
        Assert.That(matcher(new SaveAuction { Tag = "MITHRIL_PICKAXE" }), Is.False);
    }

    [Test]
    public void BreakingPowerLookupsDuringARefreshStartOneReloadAndLogOnce()
    {
        var matcher = new ActiveAuctionQueryService(null, DiHandler.GetService<FilterEngine>(), null, null)
            .GetMatcher(new() { { "BreakingPower", "7" } });
        var pending = new TaskCompletionSource<List<string>>();
        items.Setup(i => i.ItemsCategoryCategoryItemsGetAsync(ItemCategory.PICKAXE, It.IsAny<int>(), It.IsAny<CancellationToken>()))
            .Returns(pending.Task);
        MarkBreakingPowerStale();
        var auction = new SaveAuction { Tag = "TITANIUM_PICKAXE" };

        for (var i = 0; i < 1000; i++)
            Assert.That(matcher(auction), Is.True, "old values stay in use while the refresh runs");
        pending.SetException(new Exception("items service down"));

        Assert.That(SpinWait.SpinUntil(() => ErrorLogs() > 0, TimeSpan.FromSeconds(5)), "refresh failure is logged");
        Thread.Sleep(200); // give additional continuations time to run
        Assert.That(ErrorLogs(), Is.EqualTo(1));
        items.Verify(i => i.ItemsCategoryCategoryItemsGetAsync(ItemCategory.PICKAXE, It.IsAny<int>(), It.IsAny<CancellationToken>()), Times.Exactly(2));
    }

    private static void MarkBreakingPowerStale()
    {
        var field = typeof(FilterStateService).GetField("breakingPowerLoadedAt", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.That(field, Is.Not.Null, "breaking power cache timestamp");
        field.SetValue(DiHandler.GetService<FilterStateService>(), DateTime.MinValue);
    }

    private int ErrorLogs() => logger.Invocations.Count(i => i.Method.Name == nameof(ILogger.Log) && (LogLevel)i.Arguments[0] == LogLevel.Error);
}
