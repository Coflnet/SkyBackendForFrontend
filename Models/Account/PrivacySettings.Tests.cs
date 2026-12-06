using System.Text.RegularExpressions;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

public class PrivacySettingsTests
{
    private static readonly Regex Chat = new(PrivacySettings.DefaultChatRegex, RegexOptions.IgnoreCase);

    [TestCase("There was an error with the auction house!")]
    [TestCase("There was an error with the auction house! (AUCTION_EXPIRED_OR_NOT_FOUND)")]
    public void DefaultChatRegex_MatchesTheAuctionGoneError(string line)
        => Assert.That(Chat.IsMatch(line), Is.True);

    [Test]
    public void DefaultChatRegex_OnlyMatchesTheAuctionErrorAtTheStartOfTheLine()
        => Assert.That(Chat.IsMatch("Steve: There was an error with the auction house!"), Is.False);
}
