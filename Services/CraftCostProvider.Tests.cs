using System;
using System.Net;
using System.Net.Http;
using System.Net.Http.Json;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

public class CraftCostProviderTests
{
    private class Snapshot : HttpMessageHandler
    {
        public int Calls;
        public TaskCompletionSource<HttpResponseMessage> Result = new();
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.That(request.RequestUri.AbsolutePath, Is.EqualTo("/Crafts/unit-costs"));
            Calls++;
            return Result.Task;
        }
    }

    [Test]
    public async Task PublishedCostsAreSharedAcrossTagsWithoutCallingAcquisition()
    {
        var handler = new Snapshot();
        using var client = new HttpClient(handler);
        var provider = new CraftCostProvider(client, "http://crafts/");
        var paper = provider.GetUnitCraftCost("PAPER");
        var missing = provider.GetUnitCraftCost("MISSING");
        handler.Result.SetResult(new HttpResponseMessage {
            Content = JsonContent.Create(new {
                PAPER = new { cost = 42, lastUpdated = DateTime.UtcNow },
                OLD = new { cost = 5, lastUpdated = DateTime.UtcNow.AddDays(-1) },
                UNOBTAINABLE = new { cost = (double?)null, lastUpdated = DateTime.UtcNow }
            }, options: new System.Text.Json.JsonSerializerOptions())
        });
        Assert.That(await paper, Is.EqualTo(42));
        Assert.That(await missing, Is.Null);
        Assert.That(await provider.GetUnitCraftCost("OLD"), Is.Null);
        Assert.That(await provider.GetUnitCraftCost("UNOBTAINABLE"), Is.Null);
        Assert.That(handler.Calls, Is.EqualTo(1));
    }

    [Test]
    public async Task UnavailableSnapshotIsRetriedLaterWithoutRecursion()
    {
        var handler = new Snapshot();
        using var client = new HttpClient(handler);
        handler.Result.SetResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        var provider = new CraftCostProvider(client, "http://crafts");
        Assert.That(await provider.GetUnitCraftCost("PAPER"), Is.Null);
        Assert.That(await provider.GetUnitCraftCost("COAL"), Is.Null);
        Assert.That(handler.Calls, Is.EqualTo(1));
    }
}
