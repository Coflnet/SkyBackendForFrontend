using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Coflnet.Sky.Sniper.Client.Api;
using MessagePack;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Newtonsoft.Json;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

public class SniperClientTests
{
    [Test]
    public async Task GetPricesSendsMessagePackAndCachesIdenticalRequest()
    {
        var expected = new List<Sniper.Client.Model.PriceEstimate> { new() { Median = 123 } };
        var handler = new RecordingHandler(JsonConvert.SerializeObject(expected));
        var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://sniper") };
        var client = new SniperClient(httpClient, Mock.Of<ISniperApi>(), NullLogger<SniperClient>.Instance);
        var auctions = new List<SaveAuction> { new() { Tag = "TEST" } };

        var first = await client.GetPrices(auctions, false);
        var second = await client.GetPrices(auctions, false);

        Assert.Multiple(() =>
        {
            Assert.That(first.Single().Median, Is.EqualTo(123));
            Assert.That(second.Single().Median, Is.EqualTo(123));
            Assert.That(handler.CallCount, Is.EqualTo(1));
            Assert.That(handler.ContentType, Is.EqualTo("application/x-msgpack"));
            Assert.That(handler.Path, Does.StartWith("/api/sniper/prices/messagepack"));
        });
        var options = MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4Block);
        Assert.That(MessagePackSerializer.Deserialize<List<SaveAuction>>(handler.Body, options), Has.Count.EqualTo(1));
    }

    [TestCase(false)]
    [TestCase(true)]
    public async Task InventoryPricesRestoresSlotsAndKeepsAiChoice(bool includeAi)
    {
        var handler = new RecordingHandler("[{\"Median\":123},null]");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://sniper") };
        using var client = new SniperClient(httpClient, Mock.Of<ISniperApi>(), NullLogger<SniperClient>.Instance);
        SaveAuction first = new() { Tag = "FIRST" }, second = new() { Tag = "SECOND" };
        SaveAuction[] slots = [null, first, new(), second, null];

        var result = await client.GetInventoryPrices(slots, includeAi);
        var cached = await client.GetInventoryPrices(slots, includeAi);
        var otherLayout = await client.GetInventoryPrices([first, null, second], includeAi);

        var options = MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4Block);
        Assert.Multiple(() =>
        {
            Assert.That(result.Select(p => p?.Median), Is.EqualTo(new long?[] { null, 123, null, null, null }));
            Assert.That(cached, Is.SameAs(result));
            Assert.That(otherLayout.Select(p => p?.Median), Is.EqualTo(new long?[] { 123, null, null }));
            Assert.That(handler.CallCount, Is.EqualTo(2));
            Assert.That(handler.Path, Does.EndWith($"includeSelfLearning={includeAi.ToString().ToLowerInvariant()}"));
            Assert.That(MessagePackSerializer.Deserialize<List<SaveAuction>>(handler.Body, options).Select(a => a.Tag),
                Is.EqualTo(new[] { "FIRST", "SECOND" }));
        });
    }

    [TestCase(HttpStatusCode.ServiceUnavailable, "")]
    [TestCase(HttpStatusCode.OK, "null")]
    [TestCase(HttpStatusCode.OK, "[null]")]
    public async Task InventoryPricesReturnsDefaultsInOmittedSlotsWhenTheBatchFallsBack(HttpStatusCode status, string body)
    {
        var handler = new RecordingHandler(body) { Status = status };
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://sniper") };
        using var client = new SniperClient(httpClient, Mock.Of<ISniperApi>(), NullLogger<SniperClient>.Instance);

        var result = await client.GetInventoryPrices([null, new() { Tag = "FIRST" }, new(), new() { Tag = "SECOND" }], false);

        Assert.That(result.Select(p => p?.Median), Is.EqualTo(new long?[] { 0, 0, 0, 0 }));
    }

    [TestCase(HttpStatusCode.OK, null)]
    [TestCase(HttpStatusCode.ServiceUnavailable, 0)]
    public async Task InventoryPricesKeepsSuccessAndFailureDistinctForAllEmptySlots(HttpStatusCode status, long? expected)
    {
        var handler = new RecordingHandler("[]") { Status = status };
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://sniper") };
        using var client = new SniperClient(httpClient, Mock.Of<ISniperApi>(), NullLogger<SniperClient>.Instance);

        var result = await client.GetInventoryPrices([null, new()], false);

        var options = MessagePackSerializerOptions.Standard.WithCompression(MessagePackCompression.Lz4Block);
        Assert.That(MessagePackSerializer.Deserialize<List<SaveAuction>>(handler.Body, options), Is.Empty);
        Assert.That(result.Select(p => p?.Median), Is.EqualTo(new[] { expected, expected }));
    }

    [Test]
    public async Task InventoryPricesKeepsSuccessfulNullSlotsInTheStaleFallback()
    {
        var handler = new RecordingHandler("[{\"Median\":123}]");
        using var httpClient = new HttpClient(handler) { BaseAddress = new Uri("http://sniper") };
        using var client = new SniperClient(httpClient, Mock.Of<ISniperApi>(), NullLogger<SniperClient>.Instance);
        SaveAuction[] slots = [null, new() { Tag = "FIRST" }, null];
        var first = await client.GetInventoryPrices(slots, false);

        handler.Status = HttpStatusCode.ServiceUnavailable;
        await Task.Delay(TimeSpan.FromMilliseconds(1100));
        var stale = await client.GetInventoryPrices(slots, false);

        Assert.That(stale, Is.SameAs(first));
        Assert.That(stale.Select(p => p?.Median), Is.EqualTo(new long?[] { null, 123, null }));
        Assert.That(handler.CallCount, Is.EqualTo(2));
    }

    private sealed class RecordingHandler(string response) : HttpMessageHandler
    {
        public int CallCount { get; private set; }
        public byte[] Body { get; private set; }
        public string ContentType { get; private set; }
        public string Path { get; private set; }
        public HttpStatusCode Status { get; set; } = HttpStatusCode.OK;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CallCount++;
            Body = await request.Content.ReadAsByteArrayAsync(cancellationToken);
            ContentType = request.Content.Headers.ContentType?.MediaType;
            Path = request.RequestUri.PathAndQuery;
            return new HttpResponseMessage(Status)
            {
                Content = new StringContent(response, Encoding.UTF8, "application/json")
            };
        }
    }
}
