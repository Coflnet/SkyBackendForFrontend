using System.Net;
using System.Threading.Tasks;
using Coflnet.Sky.Api.Client.Api;
using Coflnet.Sky.Api.Client.Client;
using Coflnet.Sky.Api.Client.Model;
using Moq;
using NUnit.Framework;
using SaveAuction = Coflnet.Sky.Core.SaveAuction;

namespace Coflnet.Sky.Commands.Shared;

public class FlipperServiceLowestBinTests
{
    [TestCase("other", 500, 0, 500, TestName = "KeepsSingleExactMatch")]
    [TestCase("own", 100, 500, 500, TestName = "SkipsTheFlipItself")]
    [TestCase("own", 100, 0, 300, TestName = "FallsBackToSameRarity")]
    [TestCase("", 0, 0, 300, TestName = "FallsBackToSameRarityWithoutExactMatch")]
    public async Task FillsLowestBinFromOtherAuctions(string uuid, long lowest, long secondLowest, long expected)
    {
        // mocked below the generated api so that filters missing in the request are noticed
        var client = new Mock<IAsynchronousClient>();
        Setup(client, "ultimate_chimera", new(lowest, uuid, secondLowest));
        Setup(client, null, new(300, "other"));
        DiHandler.OverrideService<IPricesApi, IPricesApi>(new PricesApi(Mock.Of<ISynchronousClient>(), client.Object, new Configuration()));
        var flip = new FlipInstance
        {
            LowestBin = 0,
            Auction = new SaveAuction
            {
                Uuid = "own",
                Tag = "HYPERION",
                Tier = Core.Tier.LEGENDARY,
                Enchantments = [new(Core.Enchantment.EnchantmentType.ultimate_chimera, 5)]
            }
        };

        await FlipperService.FillVisibilityProbs(flip, new FlipSettings { Visibility = new(), BasedOnLBin = true });

        Assert.That(flip.MedianPrice, Is.EqualTo(expected));
    }

    private static void Setup(Mock<IAsynchronousClient> client, string enchant, BinResponse response) =>
        client.Setup(c => c.GetAsync<BinResponse>(It.IsAny<string>(), It.Is<RequestOptions>(o =>
                o.QueryParameters["Rarity"][0] == "LEGENDARY"
                && (o.QueryParameters.ContainsKey("Enchantment") ? o.QueryParameters["Enchantment"][0] : null) == enchant),
                It.IsAny<IReadableConfiguration>(), default))
            .ReturnsAsync(new ApiResponse<BinResponse>(HttpStatusCode.OK, response));
}
