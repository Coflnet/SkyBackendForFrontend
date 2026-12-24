using System.Collections.Generic;
using AwesomeAssertions;
using Coflnet.Sky.Core;
using Newtonsoft.Json;
using NUnit.Framework;
using FinderType = Coflnet.Sky.Core.LowPricedAuction.FinderType;

namespace Coflnet.Sky.Commands.Shared;
public class SettingsDifferTests
{
    [Test]
    public void GetDifferencesTest()
    {
        var oldSettings = new FlipSettings() { ModSettings = new() };
        var newSettings = new FlipSettings
        {
            MinProfit = 1,
            ModSettings = new ModSettings
            {
                Chat = true
            }
        };

        var result = SettingsDiffer.GetDifferences(oldSettings, newSettings);

        result.SetCommands.Should().Contain("minProfit 1");
        result.SetCommands.Should().Contain("modchat True");
    }

    [Test]
    public void GetUserDifferenceConfigExportsOnlyUserAdditionsAndOverrides()
    {
        var expertBlacklist = new ListEntry
        {
            ItemTag = "EXPERT_ITEM",
            filter = new Dictionary<string, string> { { "MinProfit", "1000000" } }
        };
        var expertWhitelist = new ListEntry { ItemTag = "EXPERT_WHITELIST_ITEM" };
        var userBlacklist = new ListEntry { ItemTag = "USER_ITEM" };
        var userWhitelist = new ListEntry { ItemTag = "USER_WHITELIST_ITEM" };
        var currentExpertConfig = new FlipSettings
        {
            MinProfit = 1_000_000,
            MinProfitPercent = 10,
            MinVolume = 2,
            MaxCost = 100_000_000,
            OnlyBin = true,
            BlackList = [expertBlacklist],
            WhiteList = [expertWhitelist]
        };
        var combinedUserConfig = new FlipSettings
        {
            BlockExport = true,
            MinProfit = 2_000_000,
            MinProfitPercent = 15,
            MinVolume = 4,
            MaxCost = 200_000_000,
            OnlyBin = true,
            BlackList = [expertBlacklist, userBlacklist],
            WhiteList = [expertWhitelist, userWhitelist]
        };

        var result = SettingsDiffer.GetUserDifferenceConfig(combinedUserConfig, currentExpertConfig);

        result.MinProfit.Should().Be(2_000_000);
        result.MinProfitPercent.Should().Be(15);
        result.MinVolume.Should().Be(4);
        result.MaxCost.Should().Be(200_000_000);
        result.OnlyBin.Should().BeFalse();
        result.BlockExport.Should().BeFalse();
        result.BlackList.Should().ContainSingle().Which.Should().Be(userBlacklist);
        result.WhiteList.Should().ContainSingle().Which.Should().Be(userWhitelist);
        result.ModSettings.Should().NotBeNull();
        result.Visibility.Should().NotBeNull();
    }

    [Test]
    public void GetUserDifferenceConfigOmitsRemovedExpertEntries()
    {
        var currentExpertConfig = new FlipSettings
        {
            BlackList = [new ListEntry { ItemTag = "EXPERT_ITEM" }],
            WhiteList = []
        };
        var combinedUserConfig = new FlipSettings
        {
            BlackList = [],
            WhiteList = []
        };

        var result = SettingsDiffer.GetUserDifferenceConfig(combinedUserConfig, currentExpertConfig);

        result.BlackList.Should().BeEmpty();
    }

    [Test]
    public void AddBlacklist()
    {
        var oldSettings = new FlipSettings() { BlackList = new() };
        var newSettings = new FlipSettings
        {
            BlackList = new List<ListEntry>
            {
                new ListEntry
                {
                    ItemTag = "tag",
                    DisplayName = "name"
                }
            }
        };

        var result = SettingsDiffer.GetDifferences(oldSettings, newSettings);

        result.BlacklistAdded.Should().Contain(new ListEntry
        {
            ItemTag = "tag",
            DisplayName = "name"
        });
    }

    [Test]
    public void EditedBlacklist()
    {
        var oldSettings = new FlipSettings()
        {
            BlackList = new List<ListEntry>
            {
                new ListEntry
                {
                    ItemTag = "tag",
                    DisplayName = "name",
                    filter = new Dictionary<string, string>
                    {
                        { "minprofit", "value" }
                    }, Tags = new List<string> { "xy" }
                }
            }
        };
        var newSettings = new FlipSettings
        {
            BlackList = new List<ListEntry>
            {
                new ListEntry
                {
                    ItemTag = "tag",
                    DisplayName = "name",
                    filter = new Dictionary<string, string>
                    {
                        { "minprofit", "value2" }
                    }, Tags = new List<string> { "xy" }
                }
            }
        };

        var result = SettingsDiffer.GetDifferences(oldSettings, newSettings);

        result.BlacklistChanged.Should().ContainKey("tagxy");
        result.BlacklistChanged["tagxy"].filter.Should()
            .ContainKey("minprofit").WhoseValue.Should().Be("value2");
    }

    [Test]
    public void RemoveNoMatch()
    {
        var oldSettings = new FlipSettings()
        {
            BlackList = new List<ListEntry>
            {
                new() {
                    ItemTag = "tag",
                    filter = new Dictionary<string, string>
                    {
                        { "minprofit", "value" },
                        { "Rarity", "epic" }
                    }
                }
            }
        };
        var newSettings = new FlipSettings
        {
            BlackList = new List<ListEntry>
            {
                new() {
                    ItemTag = "tag",
                    filter = new Dictionary<string, string>
                    {
                        { "minprofit", "value" },
                        { "Rarity", "epic" }
                    }
                }
            }
        };

        var result = SettingsDiffer.GetDifferences(oldSettings, newSettings);

        result.BlacklistRemoved.Should().BeEmpty();
        result.BlacklistChanged.Should().BeEmpty();

        newSettings.BlackList[0].filter["minprofit"] = "value2";

        result = SettingsDiffer.GetDifferences(oldSettings, newSettings);

        result.BlacklistRemoved.Should().BeEmpty();
        result.BlacklistChanged.Should().ContainKey("tagRarity=epic");
    }

    [Test]
    public void RemoveMatch()
    {
        var oldSettings = new FlipSettings()
        {
            BlackList = new List<ListEntry>
            {
                new() {
                    ItemTag = "tag",
                    filter = new Dictionary<string, string>
                    {
                        { "key", "value" }
                    }
                }
            }
        };
        var differ = new SettingsDiffer();
        var result = differ.ApplyDiff(oldSettings, new SettingsDiffer.SettingsDiff()
        {
            BlacklistRemoved = new List<ListEntry>
            {
                new() {
                    ItemTag = "tag",
                    filter = new Dictionary<string, string>
                    {
                        { "key", "value" }
                    }
                }
            }
        });

        result.BlackList.Should().BeEmpty();
    }

    [Test]
    public void DeduplicatesEntriesOnUpdate()
    {
        var oldSettings = new FlipSettings()
        {
            BlackList = new List<ListEntry>
            {
                new() {
                    ItemTag = "tag",
                    filter = new Dictionary<string, string>
                    {
                        { "key", "value" }
                    }
                },
                new() {
                    ItemTag = "tag",
                    filter = new Dictionary<string, string>
                    {
                        { "key", "value" }
                    }
                }
            }
        };
        var differ = new SettingsDiffer();
        var result = differ.ApplyDiff(oldSettings, new SettingsDiffer.SettingsDiff()
        {
            BlacklistAdded = new List<ListEntry>
            {
                new() {
                    ItemTag = "tag",
                    filter = new Dictionary<string, string>
                    {
                        { "key", "value" }
                    }
                }
            }
        });

        result.BlackList.Should().HaveCount(1);
    }

    [Test]
    public void AddWhitelist()
    {
        var oldSettings = new FlipSettings() { WhiteList = new() };;
        var differ = new SettingsDiffer();
        var diff = new SettingsDiffer.SettingsDiff()
        {
            WhitelistAdded = new List<ListEntry>
            {
                new() {
                    ItemTag = "tag",
                    DisplayName = "name"
                }
            }
        };

        var result = differ.ApplyDiff(oldSettings, diff);

        result.WhiteList.Should().Contain(new ListEntry
        {
            ItemTag = "tag",
            DisplayName = "name"
        });
    }

    [Test]
    public void UpdateWhitelistMaxCostE2E()
    {
        var oldSettings = new FlipSettings()
        {
            WhiteList = new List<ListEntry>
            {
                new() {
                    ItemTag = "tag",
                    filter = new Dictionary<string, string>
                    {
                        { "key", "value" }
                    }
                }
            }
        };
        var differ = new SettingsDiffer();
        var diff = new SettingsDiffer.SettingsDiff()
        {
            WhitelistChanged = new Dictionary<string, ListEntry>
            {
                { "tag", new()
                    {
                        ItemTag = "tag",
                        filter = new Dictionary<string, string>
                        {
                            { "key", "value2" }
                        }
                    }
                }
            }
        };

        var result = differ.ApplyDiff(oldSettings, diff);

        result.WhiteList.Should().Contain(new ListEntry
        {
            ItemTag = "tag",
            filter = new Dictionary<string, string>
            {
                { "key", "value2" }
            }
        });
    }

    [TestCase(FinderType.FLIPPER, FinderType.FLIPPER | FinderType.AI, FinderType.FLIPPER | FinderType.AI | FinderType.SNIPER,
        FinderType.FLIPPER | FinderType.SNIPER, TestName = "user removed AI, creator added sniper")]
    [TestCase(FinderType.FLIPPER | FinderType.USER, FinderType.FLIPPER, FinderType.SNIPER,
        FinderType.SNIPER | FinderType.USER, TestName = "user added USER, creator swapped finder")]
    [TestCase(FinderType.FLIPPER, FinderType.FLIPPER, FinderType.FLIPPER | FinderType.AI,
        FinderType.FLIPPER | FinderType.AI, TestName = "untouched finders follow the creator")]
    [TestCase(FinderType.FLIPPER, FinderType.FLIPPER | FinderType.AI, FinderType.AI,
        FinderType.FLIPPER, TestName = "no finder left keeps the selection of the user")]
    [TestCase(FinderType.SNIPER, FinderType.UNKOWN, FinderType.FLIPPER_AND_SNIPERS,
        FinderType.FLIPPER | FinderType.SNIPER, TestName = "no selection means the default finders")]
    public void MergeFinders(FinderType mine, FinderType loaded, FinderType updated, FinderType expected)
    {
        var result = SettingsDiffer.MergeKeepingUserChanges(
            new() { AllowedFinders = mine }, new() { AllowedFinders = loaded }, new() { AllowedFinders = updated });

        result.AllowedFinders.Should().Be(expected);
    }

    [Test]
    public void MergeKeepsChangedSettingsAndUpdatesTheRest()
    {
        var mine = MergeSettings(1, chat: false, lore: true);
        var loaded = MergeSettings(1, chat: true, lore: true);
        var updated = MergeSettings(5, chat: true, lore: false);
        updated.ModSettings.TimerX = -4;

        var result = SettingsDiffer.MergeKeepingUserChanges(mine, loaded, updated);

        result.MinProfit.Should().Be(5);
        result.ModSettings.Chat.Should().BeFalse("the user turned it off");
        result.ModSettings.TimerX.Should().Be(-4);
        result.Visibility.Lore.Should().BeFalse("the user never touched it");
    }

    [Test]
    public void MergeMetadataFollowsTheConfigAndStaysProtected()
    {
        var mine = new FlipSettings { Changer = "me", PublishedAs = "old", UsedVersion = 1, BlockExport = true };
        var updated = new FlipSettings { Changer = "creator", PublishedAs = "new", UsedVersion = 2, BasedConfig = "a:b" };

        var result = SettingsDiffer.MergeKeepingUserChanges(mine, new(), updated, skipSettings: true);

        result.Changer.Should().Be("creator");
        result.PublishedAs.Should().Be("new");
        result.UsedVersion.Should().Be(2);
        result.BasedConfig.Should().Be("a:b");
        result.BlockExport.Should().BeTrue();
        SettingsDiffer.MergeKeepingUserChanges(new(), new(), new() { BlockExport = true }).BlockExport.Should().BeTrue();
    }

    [Test]
    public void MergeSkipSettingsOnlyUpdatesLists()
    {
        var updated = MergeSettings(5, chat: true, lore: true);
        updated.WhiteList = [Entry("NEW", "1")];

        var result = SettingsDiffer.MergeKeepingUserChanges(MergeSettings(1, false, false), MergeSettings(1, false, false), updated, true);

        result.MinProfit.Should().Be(1);
        result.ModSettings.Chat.Should().BeFalse();
        result.WhiteList.Should().ContainSingle();
    }

    [Test]
    public void MergeListsKeepsEditedDeletedAndAddedEntriesOfTheUser()
    {
        var disabled = Entry("DISABLED", "1");
        disabled.Disabled = true;
        var mine = Lists(disabled, Entry("EDITED", "7"), Entry("UNTOUCHED", "1"), Entry("DROPPED", "1"), Entry("OWN", "1"));
        var loaded = Lists(Entry("DISABLED", "1"), Entry("EDITED", "1"), Entry("DELETED", "1"), Entry("UNTOUCHED", "1"), Entry("DROPPED", "1"));
        var updated = Lists(Entry("DISABLED", "2"), Entry("EDITED", "2"), Entry("DELETED", "2"), Entry("UNTOUCHED", "2"), Entry("NEW", "2"));
        var before = JsonConvert.SerializeObject(new[] { loaded, updated });

        var result = SettingsDiffer.MergeKeepingUserChanges(mine, loaded, updated);

        ListEntry[] expected = [disabled, Entry("EDITED", "7"), Entry("UNTOUCHED", "2"), Entry("OWN", "1"), Entry("NEW", "2")];
        result.BlackList.Should().BeEquivalentTo(expected);
        result.WhiteList.Should().BeEquivalentTo(expected);
        result.WhiteList.Should().NotContain(e => updated.WhiteList.Exists(u => ReferenceEquals(u, e)), "the config must not be aliased");
        JsonConvert.SerializeObject(new[] { loaded, updated }).Should().Be(before);
    }

    [Test]
    public void MergeAddsNoReplacementForAnItemWhenTheUserDisabledOne()
    {
        // profit filters are not part of the key, so it is unknown which new entry replaces which
        var disabled = Entry("ITEM", "2");
        disabled.Disabled = true;

        var result = SettingsDiffer.MergeKeepingUserChanges(
            Lists(Entry("ITEM", "1"), disabled), Lists(Entry("ITEM", "1"), Entry("ITEM", "2")), Lists(Entry("ITEM", "20"), Entry("ITEM", "10")));

        result.BlackList.Should().BeEquivalentTo([disabled]);
    }

    [Test]
    public void MergeDropsEntriesTheCreatorRemovedNextToOneTheUserDeleted()
    {
        var result = SettingsDiffer.MergeKeepingUserChanges(
            Lists(Entry("ITEM", "1")), Lists(Entry("ITEM", "1"), Entry("ITEM", "2")), Lists(Entry("ITEM", "2")));

        result.BlackList.Should().BeEmpty("a kept entry of the config would count as the user's own and get exportable");
    }

    [Test]
    public void MergeKeepsSettingsWhenTheLoadedConfigHadNone()
    {
        var mine = new FlipSettings { ModSettings = new() { ShortNumbers = false } };

        var result = SettingsDiffer.MergeKeepingUserChanges(mine, new(), new() { ModSettings = new() { ShortNumbers = true } });

        result.ModSettings.ShortNumbers.Should().BeFalse("the default is on, so the user turned it off");
    }

    [Test]
    public void MergedEntriesOfTheConfigAreNoUserDifference()
    {
        var updated = Lists(Entry("ITEM", "2"), Entry("ITEM", "1"));

        var result = SettingsDiffer.MergeKeepingUserChanges(Lists(Entry("ITEM", "1")), Lists(Entry("ITEM", "1")), updated);

        SettingsDiffer.GetUserDifferenceConfig(result, updated).BlackList.Should().BeEmpty("purchased entries must not get exportable");
    }

    [TestCase("ITEM", "MinProfit")]
    [TestCase("ITEM", "minProfitPercentage")]
    [TestCase(null, "MinProfitPercentage")]
    public void MergeKeepsDeletedEntryDeletedWhenTheOneOfTheBaseConfigReplacesIt(string item, string filter)
    {
        var loaded = new ListEntry { ItemTag = item, filter = new() { { "ItemCategory", "DRILL" }, { filter, "7" } }, Tags = ["drill"] };
        var fromBase = new ListEntry { ItemTag = item, filter = new() { { "ItemCategory", "DRILL" }, { filter, "8" } }, Tags = ["drill", "from BaseConfig"] };

        SettingsDiffer.MergeKeepingUserChanges(Lists(), Lists(loaded), Lists(fromBase)).BlackList.Should().BeEmpty();
    }

    [TestCase(false)]
    [TestCase(true)]
    public void MergedEntryThatMovedBetweenConfigAndBaseIsNoUserDifference(bool toBase)
    {
        var own = Entry("ITEM", "1");
        var ofBase = Entry("ITEM", "1");
        ofBase.Tags = ["from BaseConfig"];
        var (before, after) = toBase ? (own, ofBase) : (ofBase, own);

        var merged = SettingsDiffer.MergeKeepingUserChanges(Lists(before.Clone()), Lists(before), Lists(after));

        merged.BlackList.Should().ContainSingle();
        SettingsDiffer.GetDifferences(Lists(after), merged).GetDiffCount().Should().Be(0, "backups export differences as entries of the user");
    }

    [Test]
    public void MergedEntryWithReorderedFiltersIsNoUserDifference()
    {
        var before = new ListEntry { filter = new() { { "ItemCategory", "DRILL" }, { "MinProfitPercentage", "15" } } };
        var after = new ListEntry { filter = new() { { "MinProfitPercentage", "15" }, { "ItemCategory", "DRILL" } } };

        var merged = SettingsDiffer.MergeKeepingUserChanges(Lists(before.Clone()), Lists(before), Lists(after));

        merged.BlackList.Should().ContainSingle();
        SettingsDiffer.GetDifferences(Lists(after), merged).GetDiffCount().Should().Be(0, "backups export differences as entries of the user");
    }

    [Test]
    public void RemovingOneOfSeveralEntriesOfAnItemIsADifference()
    {
        var result = SettingsDiffer.GetDifferences(Lists(Entry("ITEM", "1"), Entry("ITEM", "2")), Lists(Entry("ITEM", "2")));

        result.BlacklistRemoved.Should().ContainSingle("creators can't publish an update without a difference").Which.Should().Be(Entry("ITEM", "1"));
    }

    private static ListEntry Entry(string tag, string minProfit) =>
        new() { ItemTag = tag, filter = new() { { "MinProfit", minProfit } } };

    private static FlipSettings Lists(params ListEntry[] entries) =>
        new() { BlackList = [.. entries], WhiteList = [.. entries] };

    private static FlipSettings MergeSettings(long minProfit, bool chat, bool lore) =>
        new() { MinProfit = minProfit, ModSettings = new() { Chat = chat }, Visibility = new() { Lore = lore } };
}
