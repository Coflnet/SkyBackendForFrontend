using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Settings.Client.Api;
using Coflnet.Sky.Settings.Client.Client;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

[NonParallelizable]
public class SettingsRecoveryTests
{
    [Test]
    public async Task SuppressedEchoConfirmsWriteAndMissingEchoReloadsLatestValue()
    {
        var api = new Mock<ISettingsApi>();
        api.SetupSequence(a => a.GetSettingWithHttpInfoAsync("user", "setting", 0, default))
            .ReturnsAsync(new ApiResponse<string>(HttpStatusCode.OK, new Multimap<string, string>(), "1"))
            .ReturnsAsync(new ApiResponse<string>(HttpStatusCode.OK, new Multimap<string, string>(), "4"));
        var service = new SettingsService(new ConfigurationBuilder().Build(), NullLogger<SettingsService>.Instance, api.Object);
        DiHandler.OverrideService<SettingsService, SettingsService>(service);
        DiHandler.OverrideService<ILogger<SelfUpdatingValue<int>>, ILogger<SelfUpdatingValue<int>>>(NullLogger<SelfUpdatingValue<int>>.Instance);
        using var settings = await SelfUpdatingValue<int>.Create("user", "setting");
        settings.ShouldPreventUpdate = v => v == 2;
        api.Setup(a => a.UpdateSettingAsync("user", "setting", "\"2\"", 0, It.IsAny<CancellationToken>()))
            .Callback(() => settings.Receive(1, 2)).Returns(Task.CompletedTask);
        await settings.Update(2);
        Assert.That(settings.Value, Is.EqualTo(1));
        api.Verify(a => a.GetSettingWithHttpInfoAsync("user", "setting", 0, default), Times.Once);

        await settings.Update(3);
        Assert.That(settings.Value, Is.EqualTo(4));
        settings.Receive(1, 3);
        Assert.That(settings.Value, Is.EqualTo(4), "an old subscription cannot undo the refresh");
    }

    [Test]
    public void InvalidReplacementDoesNotSilenceThePreviousSubscription()
    {
        using var settings = SelfUpdatingValue<int>.CreateNoUpdate(0);
        settings.Receive(1, 1);
        settings.OnChange += v => { if (v == 2) throw new FormatException(); };
        Assert.Throws<FormatException>(() => settings.Receive(2, 2));
        settings.Receive(1, 3);
        Assert.That(settings.Value, Is.EqualTo(3));
    }

    [Test]
    public void MalformedSessionTokenNeverAppearsInLogArguments()
    {
        var logger = new Mock<ILogger<TokenService>>();
        var config = new ConfigurationBuilder().AddInMemoryCollection().Build();
        config["JWT_SECRET"] = new string('x', 32);
        var service = new TokenService(config, logger.Object);
        const string input = "bad-test-credential";
        Assert.That(service.TryGetEmailFromToken(input, out _), Is.False);
        foreach (var call in logger.Invocations)
            Assert.That(string.Join(" ", call.Arguments), Does.Not.Contain(input));
    }
}
