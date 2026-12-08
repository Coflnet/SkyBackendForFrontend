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

    // the mod strips the colour codes and keeps the centering spaces
    [TestCase("  SLAYER QUEST STARTED!")]
    [TestCase("   » Slay 4,800 Combat XP worth of Zombies.")]
    [TestCase("» Slay 33,600 Combat XP worth of Blazes.")]
    public void DefaultChatRegex_MatchesTheSlayerQuestStart(string line)
        => Assert.That(Chat.IsMatch(line), Is.True);

    [TestCase("Steve: » Slay 4,800 Combat XP worth of Zombies.")]
    [TestCase("[MVP+] Steve: SLAYER QUEST STARTED!")]
    public void DefaultChatRegex_IgnoresSlayerLinesTypedByPlayers(string line)
        => Assert.That(Chat.IsMatch(line), Is.False);
}
