using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using Coflnet.Sky.Api.Client.Model;
using Coflnet.Sky.Core;

namespace Coflnet.Sky.Commands.Shared;
public class SettingsDiffer
{
    /// <summary>
    /// Compares two settings objects and returns the differences
    /// </summary>
    /// <param name="oldSettings">The old settings</param>
    /// <param name="newSettings">The new settings</param>
    /// <returns>The differences between the two settings</returns>
    public static SettingsDiff GetDifferences(FlipSettings oldSettings, FlipSettings newSettings)
    {
        var differences = new SettingsDiff();
        if (oldSettings == null || newSettings == null)
        {
            return differences;
        }
        // iterate over all properties of settings
        AssignSetCommandsDiff(oldSettings, newSettings, differences);
        AssignSetCommandsDiff(oldSettings.ModSettings, newSettings.ModSettings, differences, "mod");
        AssignSetCommandsDiff(oldSettings.Visibility, newSettings.Visibility, differences, "show");


        CompareList(differences.BlacklistAdded, differences.BlacklistChanged, differences.BlacklistRemoved, oldSettings.BlackList, newSettings.BlackList);
        CompareList(differences.WhitelistAdded, differences.WhitelistChanged, differences.WhitelistRemoved, oldSettings.WhiteList, newSettings.WhiteList);

        return differences;
    }

    /// <summary>
    /// Creates an exportable config containing the user's additions and overrides,
    /// without including unchanged settings from the current Expert Config.
    /// </summary>
    /// <remarks>
    /// The combined config must be based on the supplied current Expert Config.
    /// Deletions are intentionally omitted because a standalone <see cref="FlipSettings"/>
    /// cannot represent removal tombstones.
    /// </remarks>
    public static FlipSettings GetUserDifferenceConfig(FlipSettings combinedUserConfig, FlipSettings currentExpertConfig)
    {
        var difference = GetDifferences(currentExpertConfig, combinedUserConfig);
        var userConfig = new FlipSettings
        {
            BlackList = [],
            WhiteList = [],
            ModSettings = new(),
            Visibility = new()
        };
        return new SettingsDiffer().ApplyDiff(userConfig, difference);
    }

    /// <summary>
    /// Moves <paramref name="mine"/> (changed in place) from what the loaded config version supplied to what the updated one supplies.
    /// Settings and list entries the user changed since stay. Hotkeys and <see cref="FlipSettings.Filters"/> are not merged.
    /// </summary>
    public static FlipSettings MergeKeepingUserChanges(FlipSettings mine, FlipSettings loaded, FlipSettings updated, bool skipSettings = false)
    {
        var blockExport = mine.BlockExport || updated.BlockExport;
        mine.BlackList = MergeList(mine.BlackList, loaded.BlackList, updated.BlackList);
        mine.WhiteList = MergeList(mine.WhiteList, loaded.WhiteList, updated.WhiteList);
        // otherwise the matchers of the previous lists are kept
        mine.ClearListMatchers();
        if (!skipSettings)
        {
            MergeFields(mine, loaded, updated);
            MergeFields(mine.ModSettings, loaded.ModSettings, updated.ModSettings);
            MergeFields(mine.Visibility, loaded.Visibility, updated.Visibility);
        }
        // metadata describes the config, it is never a change of the user
        mine.PublishedAs = updated.PublishedAs;
        mine.UsedVersion = updated.UsedVersion;
        mine.BasedConfig = updated.BasedConfig;
        mine.Changer = updated.Changer;
        mine.BlockExport = blockExport;
        return mine;
    }

    private static void MergeFields<T>(T mine, T loaded, T updated)
    {
        // without all three it is unknown what the user changed
        if (mine == null || loaded == null || updated == null)
            return;
        foreach (var field in typeof(T).GetFields().Where(IsDiffable))
        {
            var current = field.GetValue(mine);
            var previous = field.GetValue(loaded);
            var next = field.GetValue(updated);
            if (Equals(current, previous))
                field.SetValue(mine, next);
            else if (current is LowPricedAuction.FinderType finders)
                field.SetValue(mine, MergeFinders(finders, (LowPricedAuction.FinderType)previous, (LowPricedAuction.FinderType)next));
        }
    }

    private static LowPricedAuction.FinderType MergeFinders(
        LowPricedAuction.FinderType mine, LowPricedAuction.FinderType loaded, LowPricedAuction.FinderType updated)
    {
        mine = Effective(mine);
        loaded = Effective(loaded);
        var added = mine & ~loaded;
        var removed = loaded & ~mine;
        var merged = (Effective(updated) | added) & ~removed;
        // no finder at all would select the default ones
        return merged == LowPricedAuction.FinderType.UNKOWN ? mine : merged;

        static LowPricedAuction.FinderType Effective(LowPricedAuction.FinderType finders)
            => finders == LowPricedAuction.FinderType.UNKOWN ? LowPricedAuction.FinderType.SNIPERS : finders;
    }

    private static List<ListEntry> MergeList(List<ListEntry> mine, List<ListEntry> loaded, List<ListEntry> updated)
    {
        var mineLookup = (mine ?? []).ToLookup(GetMergeKey);
        var loadedLookup = (loaded ?? []).ToLookup(GetMergeKey);
        var updatedLookup = (updated ?? []).ToLookup(GetMergeKey);
        return mineLookup.Concat(updatedLookup).Select(g => g.Key).Distinct()
            .SelectMany(key => MergeEntries(mineLookup[key].ToList(), loadedLookup[key].ToList(), updatedLookup[key].ToList()))
            .ToList();
    }

    /// <summary>
    /// An entry of a config overrides the one of its base no matter its profit filters, so both are the same entry
    /// </summary>
    private static string GetMergeKey(ListEntry entry)
    {
        string[] ignore = ["MinProfit", "Profit", "ProfitPercentage", "MinProfitPercentage", "EstProfitPerHour"];
        return GetKey(new ListEntry
        {
            ItemTag = entry.ItemTag,
            Tags = entry.Tags?.Where(t => t != "from BaseConfig").ToList(),
            filter = entry.filter?.Where(f => !ignore.Contains(f.Key, System.StringComparer.OrdinalIgnoreCase)).ToDictionary(f => f.Key, f => f.Value)
        });
    }

    /// <summary>
    /// Entries sharing a key can't be told apart, so new ones are only added when the user changed none of those they replace
    /// </summary>
    private static IEnumerable<ListEntry> MergeEntries(List<ListEntry> mine, List<ListEntry> loaded, List<ListEntry> updated)
    {
        var replaced = loaded.Where(e => !updated.Contains(e)).ToList();
        var added = replaced.All(mine.Contains)
            ? updated.Where(e => !loaded.Contains(e) && !mine.Contains(e)).Select(e => e.Clone())
            : [];
        return mine.Where(e => !replaced.Contains(e)).Select(AsPublished).Concat(added);

        ListEntry AsPublished(ListEntry entry)
        {
            // equal entries can still have another key, after moving between the config and its base or reordering filters
            var current = updated.Find(entry.Equals);
            if (current == null)
                return entry;
            entry.Tags = current.Tags;
            entry.filter = current.filter;
            return entry;
        }
    }

    public FlipSettings ApplyDiff(FlipSettings settings, SettingsDiff settingsDiff, bool skipNonfilter = false)
    {
        var updater = new SettingsUpdater();
        var error = new List<(string message, ListEntry affected)>();
        if (!skipNonfilter)
        {
            foreach (var command in settingsDiff.SetCommands)
            {
                var parts = command.Split(' ');
                updater.Update(settings, parts[0], string.Join(' ', parts.Skip(1)));
            }
        }

        var blackList = settings.BlackList ?? new List<ListEntry>();
        var whiteList = settings.WhiteList ?? new List<ListEntry>();
        UpdateFilterList(error, blackList, settingsDiff.BlacklistAdded, settingsDiff.BlacklistChanged, settingsDiff.BlacklistRemoved);
        UpdateFilterList(error, whiteList, settingsDiff.WhitelistAdded, settingsDiff.WhitelistChanged, settingsDiff.WhitelistRemoved);

        return settings;
    }

    private static void UpdateFilterList(List<(string message, ListEntry affected)> error, List<ListEntry> currentList, List<ListEntry> added, Dictionary<string, ListEntry> changed, List<ListEntry> removed)
    {
        var listLookup = currentList.ToLookup(e => GetKey(e));
        foreach (var command in added)
        {
            if (listLookup.Contains(GetKey(command)) && listLookup[GetKey(command)].Any(e => ListEntry.comparer.Equals(command.filter, e.filter)))
            {
                error.Add(($"Could not add blacklist entry, already exists", command));
                continue;
            }
            currentList.Add(command);
        }
        foreach (var command in changed)
        {
            var previous = currentList.FirstOrDefault(e => GetKey(e) == command.Key);
            if (previous != null)
            {
                currentList.Remove(previous);
            }
            else
            {
                error.Add(($"Could not find previous entry to remove", command.Value));
            }
            currentList.Add(command.Value);
        }
        var alltoRemove = removed.Concat(currentList.GroupBy(e => GetKey(e)).SelectMany(g => g.Skip(1)).ToList());
        foreach (var command in alltoRemove)
        {
            var match = currentList.FirstOrDefault(e => GetKey(e) == GetKey(command));
            if (match != default)
                currentList.Remove(match);
        }
    }

    private static void CompareList(List<ListEntry> added, Dictionary<string, ListEntry> changed, List<ListEntry> removed, List<ListEntry> oldBlacklist, List<ListEntry> newBlacklist)
    {
        if (oldBlacklist == null || newBlacklist == null)
        {
            return;
        }
        var oldLookup = oldBlacklist.ToLookup(e => GetKey(e));
        // iterate over all blacklist entries
        foreach (var entry in newBlacklist)
        {
            var elementKey = GetKey(entry);
            // if the entry is not in the old blacklist
            if (!oldLookup.Contains(elementKey))
            {
                // add the entry to the blacklist added list
                added.Add(entry);
            }
            else if (!oldLookup[elementKey].Contains(entry))
            {
                // add the entry to the blacklist changed list
                changed[elementKey] = entry;
            }
        }
        // iterate over all old blacklist entries
        foreach (var entry in oldBlacklist)
        {
            var elementKey = GetKey(entry);
            // if the entry is not in the new blacklist and not replaced
            if (!newBlacklist.Contains(entry) && !changed.ContainsKey(elementKey))
            {
                // add the entry to the blacklist removed list
                removed.Add(entry);
            }
        }
    }

    private static string GetKey(ListEntry e)
    {
        // filters used to narrow down an item, not affecting actual actions are part of the id
        var relevantFilters = e.filter?.Where(f =>
            !f.Key.Equals("MaxCost", System.StringComparison.OrdinalIgnoreCase)
            && !f.Key.Equals("Minprofit", System.StringComparison.OrdinalIgnoreCase)
            && !f.Key.Equals("profit", System.StringComparison.OrdinalIgnoreCase)
            && !f.Key.Equals("PricePerUnit", System.StringComparison.OrdinalIgnoreCase)
            && !f.Key.Equals("StartingBid", System.StringComparison.OrdinalIgnoreCase)
            && !f.Key.Equals("ProfitPercentage", System.StringComparison.OrdinalIgnoreCase)
            || e.ItemTag == null // no item, all filters are relevant
        ).Select(f => f.Key + "=" + f.Value);
        return e.ItemTag + (e.Tags == null ? string.Empty : string.Join(',', e.Tags))
            + (relevantFilters == null ? string.Empty : string.Join(',', relevantFilters));
    }

    private static void AssignSetCommandsDiff<T>(T oldSettings, T newSettings, SettingsDiff differences, string prefix = "")
    {
        if (oldSettings == null || newSettings == null)
        {
            return;
        }
        foreach (var property in typeof(T).GetFields().Where(IsDiffable))
        {
            // get the value of the property in the old settings
            var oldValue = property.GetValue(oldSettings);
            // get the value of the property in the new settings
            var newValue = property.GetValue(newSettings);
            var dataMembername = property.GetCustomAttribute<DataMemberAttribute>().Name;
            // if the values are not equal
            if (!Equals(oldValue, newValue)
                && !dataMembername.Equals(
                    "blockExport", System.StringComparison.OrdinalIgnoreCase))
            {
                // add a set command to the differences
                differences.SetCommands.Add($"{prefix + dataMembername} {newValue}");
            }
        }
    }

    private static bool IsDiffable(FieldInfo field) =>
        (!field.FieldType.IsClass || field.FieldType == typeof(string))
        && field.GetCustomAttribute<DataMemberAttribute>()?.Name != null;

    public class SettingsDiff
    {
        public List<string> SetCommands { get; set; } = [];
        public List<ListEntry> BlacklistAdded { get; set; } = [];
        public Dictionary<string, ListEntry> BlacklistChanged { get; set; } = [];
        public List<ListEntry> BlacklistRemoved { get; set; } = [];
        public List<ListEntry> WhitelistAdded { get; set; } = [];
        public Dictionary<string, ListEntry> WhitelistChanged { get; set; } = [];
        public List<ListEntry> WhitelistRemoved { get; set; } = [];
        public System.DateTime CreatedAt { get; set; } = System.DateTime.UtcNow;

        public int GetDiffCount()
        {
            return SetCommands.Count + BlacklistAdded.Count + BlacklistChanged.Count + BlacklistRemoved.Count + WhitelistAdded.Count + WhitelistChanged.Count + WhitelistRemoved.Count;
        }
    }
}
