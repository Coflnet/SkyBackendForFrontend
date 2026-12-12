using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Coflnet.Sky.Items.Client.Model;
using Coflnet.Sky.Mayor.Client.Model;
using dev;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Newtonsoft.Json;
using RestSharp;
using Cassandra;

namespace Coflnet.Sky.Commands.Shared;
public class FilterStateService : BackgroundService
{
    private static readonly DateTimeOffset MayorChangeAnchor = new(2019, 6, 12, 23, 15, 0, TimeSpan.Zero);
    private static readonly TimeSpan MayorCycle = TimeSpan.FromHours(124);
    private static readonly TimeSpan MayorUpdateDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MayorUpdateRetryDelay = TimeSpan.FromMinutes(5);

    public class FilterState
    {

        public ConcurrentDictionary<ItemCategory, HashSet<string>> itemCategories { get; set; } = new();
        public string CurrentMayor { get; set; }
        public string NextMayor { get; set; }
        public string PreviousMayor { get; set; }
        public DateTime LastUpdate { get; set; }
        public ConcurrentDictionary<int, HashSet<string>> IntroductionAge { get; set; } = new();
        public HashSet<string> ExistingTags { get; set; } = new();
        public HashSet<string> CurrentPerks { get; set; } = new();
        public HashSet<string> NextPerks { get; set; } = new();
        public HashSet<string> KnownYoutuberUuids { get; set; } = new();
    }

    private SemaphoreSlim updateLock = new SemaphoreSlim(1, 1);

    public FilterState State { get; }

    private DateTime lastYoutuberLoad = DateTime.MinValue;

    private Sky.Mayor.Client.Api.IMayorApi mayorApi;
    private Items.Client.Api.IItemsApi itemsApi;
    private ILogger<FilterStateService> logger;

    public FilterStateService(ILogger<FilterStateService> logger, Sky.Mayor.Client.Api.IMayorApi mayorApi, Items.Client.Api.IItemsApi itemsApi, FilterState state = null)
    {
        this.logger = logger;
        this.mayorApi = mayorApi;
        this.itemsApi = itemsApi;
        State = state ?? new FilterState();
    }

    public async Task UpdateState()
    {
        if (DateTime.Now - State.LastUpdate > TimeSpan.FromHours(1))
        {
            State.LastUpdate = DateTime.Now;
        }
        else
            return;
        await UpdateMayorState();
        foreach (var item in State.itemCategories.Keys)
        {
            try
            {
                await LoadItemCategory(item);
            }
            catch (Exception e)
            {
                logger.LogError(e, "Could not load item category {0}", item);
            }
        }
        /*
         Don't refresh to not introduce new tags as known that would be filtered
         var items = await itemsApi.ItemNamesGetAsync();
         foreach (var item in items.Select(i => i.Tag))
         {
             State.ExistingTags.Add(item);
         }*/
        foreach (var item in State.IntroductionAge)
        {
            if (item.Key <= 1)
                continue;
            var newItems = await itemsApi.ItemsRecentGetAsync(item.Key);
            if (newItems == null)
            {
                logger.LogError("Could not load new items from {0} days", item.Key);
                continue;
            }
            State.IntroductionAge[item.Key] = new HashSet<string>(newItems);
        }
        await LoadKnownYoutubersAsync();
        logger.LogInformation("Loaded {0} item tags", State.ExistingTags.Count);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested && !await UpdateMayorState())
            await Task.Delay(MayorUpdateRetryDelay, stoppingToken);

        while (!stoppingToken.IsCancellationRequested)
        {
            await Task.Delay(DelayUntilNextMayorUpdate(DateTimeOffset.UtcNow), stoppingToken);
            while (!await UpdateMayorState() && !stoppingToken.IsCancellationRequested)
                await Task.Delay(MayorUpdateRetryDelay, stoppingToken);
        }
    }

    internal static TimeSpan DelayUntilNextMayorUpdate(DateTimeOffset now)
    {
        var firstUpdate = MayorChangeAnchor + MayorUpdateDelay;
        if (now < firstUpdate)
            return firstUpdate - now;
        var completedCycles = (now - firstUpdate).Ticks / MayorCycle.Ticks;
        return firstUpdate.AddTicks((completedCycles + 1) * MayorCycle.Ticks) - now;
    }

    internal async Task<bool> UpdateMayorState()
    {
        try
        {
            State.PreviousMayor = mayorApi.MayorLastGet().ToLower();
            State.NextMayor = (await mayorApi.MayorNextGetAsync())?.Name?.ToLower();
            if (!UpdateCurrentPerks())
                return false;
            logger.LogInformation("Current mayor is {current}, perks: {perks}", State.CurrentMayor, string.Join(", ", State.CurrentPerks));
            return true;
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not load mayor");
            return false;
        }
    }

    private async Task LoadKnownYoutubersAsync()
    {
        try
        {
            var session = DiHandler.GetService<ISession>();
            // Query youtubers table for all uuids. Table is managed by YoutuberService in SkyModCommands.
            var rs = session.Execute(new SimpleStatement("SELECT uuid FROM youtubers"));
            var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rs)
            {
                try
                {
                    if (!row.IsNull("uuid"))
                    {
                        var uuid = row.GetValue<string>("uuid");
                        if (!string.IsNullOrWhiteSpace(uuid))
                            set.Add(uuid);
                    }
                }
                catch (Exception)
                {
                    // ignore bad rows
                }
            }
            State.KnownYoutuberUuids = set;
            lastYoutuberLoad = DateTime.Now;
            logger.LogInformation("Loaded {0} known youtubers into filter state", set.Count);
        }
        catch (Exception e)
        {
            logger.LogWarning(e, "Could not load known youtubers from cassandra");
        }
    }

    private bool UpdateCurrentPerks()
    {
        var restsharp = new RestClient("https://api.hypixel.net");
        var mayorResponse = restsharp.Execute(new RestRequest("/v2/resources/skyblock/election"));
        var mayors = JsonConvert.DeserializeObject<MayorResponse>(mayorResponse.Content);
        if (!mayors.success)
        {
            logger.LogWarning("Could not load current mayor");
            return false;
        }
        var mayor = mayors.mayor?.perks?.Select(p => p.name).ToList();
        if (mayor == null || mayor.Count == 0)
        {
            logger.LogWarning("Mayor perks came back empty, keeping previous {count} perks", State.CurrentPerks.Count);
            return false;
        }
        var minister = mayors.mayor?.minister?.perk?.name;
        var newPerks = new HashSet<string>(mayor);
        if (minister != null)
            newPerks.Add(minister);
        State.CurrentPerks = newPerks;
        State.CurrentMayor = mayors.mayor.name.ToLower();
        var currentElection = mayors.current;
        if (currentElection == null)
        {
            State.NextPerks = [];
            return true;
        }
        if (currentElection.candidates.All(c => c.votes == 0))
        {
            // on hidden elections all perks may be possible 
            // https://discord.com/channels/267680588666896385/1369933748501610506
            State.NextPerks.Clear();
            foreach (var candidate in currentElection.candidates)
            {
                foreach (var perk in candidate.perks)
                {
                    State.NextPerks.Add(perk.name);
                }
            }
            return true;
        }
        var probableWinner = currentElection.candidates
            .OrderByDescending(c => c.votes)
            .FirstOrDefault().perks.Select(p => p.name).ToList();
        State.NextPerks.Clear();
        foreach (var perk in probableWinner)
        {
            State.NextPerks.Add(perk);
        }
        var runnerUp = currentElection.candidates
            .OrderByDescending(c => c.votes)
            .Skip(1)
            .FirstOrDefault().perks.Where(p => p.minister).Select(p => p.name).FirstOrDefault();
        if (runnerUp != null)
            State.NextPerks.Add(runnerUp);
        return true;
    }

    private readonly ConcurrentDictionary<ItemCategory, Lazy<Task>> categoryLoads = new();

    /// <summary>
    /// Makes sure the tags of a category are loaded. Concurrent callers share one load,
    /// the set is built locally and published only when complete (published sets are never mutated).
    /// A failed load is not cached, the next call retries.
    /// </summary>
    public Task GetItemCategory(ItemCategory category)
    {
        if (State.itemCategories.ContainsKey(category))
            return Task.CompletedTask;
        return LoadItemCategory(category);
    }

    /// <summary>Reloads a category, sharing the load with concurrent callers</summary>
    private Task LoadItemCategory(ItemCategory category)
    {
        Lazy<Task> created = null;
        created = new Lazy<Task>(() => LoadItemCategoryOnce(category, created));
        return categoryLoads.GetOrAdd(category, created).Value;
    }

    private async Task LoadItemCategoryOnce(ItemCategory category, Lazy<Task> self)
    {
        try
        {
            var items = await itemsApi.ItemsCategoryCategoryItemsGetAsync(category);
            if (items == null)
            {
                Activity.Current?.AddTag("error", "could_not_load");
                throw new CoflnetException("could_not_load", $"Could not load items for category {category}");
            }
            State.itemCategories[category] = new HashSet<string>(items);
        }
        finally
        {
            categoryLoads.TryRemove(new KeyValuePair<ItemCategory, Lazy<Task>>(category, self));
        }
    }

    private static readonly ItemCategory[] BreakingPowerCategories = { ItemCategory.PICKAXE, ItemCategory.DRILL, ItemCategory.GAUNTLET };
    private static readonly TimeSpan BreakingPowerRefreshInterval = TimeSpan.FromHours(1);
    private const int BreakingPowerParallelism = 8;
    private static readonly Regex BreakingPowerPattern = new(@"Breaking Power (\d{1,3})", RegexOptions.Compiled);
    private static readonly Regex ColorCode = new("§.", RegexOptions.Compiled);
    private volatile IReadOnlyDictionary<string, int> breakingPower;
    private DateTime breakingPowerLoadedAt;
    private Lazy<Task> breakingPowerLoad;

    /// <summary>
    /// Makes sure the breaking power of mining tools is loaded, the first call waits for the load
    /// </summary>
    public Task EnsureBreakingPowerLoaded()
    {
        return breakingPower == null ? LoadBreakingPower() : Task.CompletedTask;
    }

    /// <summary>
    /// Breaking power of an item tag, 0 if it has none.
    /// Values never expire, once they are older than the refresh interval a background reload replaces them.
    /// </summary>
    public int GetBreakingPower(string tag)
    {
        var current = breakingPower;
        if (current == null)
            return 0;
        if (DateTime.UtcNow - breakingPowerLoadedAt > BreakingPowerRefreshInterval)
            RefreshBreakingPowerInBackground();
        return tag != null && current.TryGetValue(tag, out var power) ? power : 0;
    }

    /// <summary>Starts one refresh, lookups while it runs return without allocating</summary>
    private void RefreshBreakingPowerInBackground()
    {
        if (Volatile.Read(ref breakingPowerLoad) != null)
            return;
        var created = new Lazy<Task>(LoadBreakingPowerOnce);
        if (Interlocked.CompareExchange(ref breakingPowerLoad, created, null) != null)
            return;
        created.Value.ContinueWith(t => logger.LogError(t.Exception, "Could not refresh breaking power"),
            TaskContinuationOptions.OnlyOnFaulted);
    }

    /// <summary>Loads or refreshes the breaking power, concurrent callers share one load</summary>
    private Task LoadBreakingPower()
    {
        var created = new Lazy<Task>(LoadBreakingPowerOnce);
        return (Interlocked.CompareExchange(ref breakingPowerLoad, created, null) ?? created).Value;
    }

    private async Task LoadBreakingPowerOnce()
    {
        var previous = breakingPower ?? new Dictionary<string, int>();
        try
        {
            var result = new ConcurrentDictionary<string, int>();
            foreach (var category in BreakingPowerCategories)
            {
                var tags = await itemsApi.ItemsCategoryCategoryItemsGetAsync(category)
                    ?? throw new CoflnetException("could_not_load", $"Could not load items for category {category}");
                await Parallel.ForEachAsync(tags, new ParallelOptions { MaxDegreeOfParallelism = BreakingPowerParallelism }, async (tag, ct) =>
                {
                    var power = await LoadBreakingPower(tag, previous);
                    if (power > 0)
                        result[tag] = power;
                });
            }
            breakingPower = new Dictionary<string, int>(result);
        }
        finally
        {
            // a failed refresh keeps the old values and is retried after the next interval
            breakingPowerLoadedAt = DateTime.UtcNow;
            breakingPowerLoad = null;
        }
    }

    private async Task<int> LoadBreakingPower(string tag, IReadOnlyDictionary<string, int> previous)
    {
        try
        {
            return ParseBreakingPower(await itemsApi.ItemItemTagDescriptionsGetAsync(tag));
        }
        catch (Exception e)
        {
            logger.LogError(e, "Could not load the description of {tag}", tag);
            return previous.GetValueOrDefault(tag);
        }
    }

    /// <summary>Highest "Breaking Power N" in the lore lines, 0 if there is none</summary>
    internal static int ParseBreakingPower(IEnumerable<string> lines)
    {
        var max = 0;
        foreach (var line in lines ?? Enumerable.Empty<string>())
        {
            var match = BreakingPowerPattern.Match(ColorCode.Replace(line ?? "", ""));
            if (match.Success)
                max = Math.Max(max, int.Parse(match.Groups[1].Value));
        }
        return max;
    }

    public HashSet<string> GetIntroductionAge(int days)
    {
        if (!State.IntroductionAge.TryGetValue(days, out var existing))
        {
            var items = itemsApi.ItemsRecentGetAsync(days).Result;
            if (items == null && days == 1)
                return new HashSet<string>(); // handled via known tags
            if (items == null)
            {
                Activity.Current?.AddTag("error", "could_not_load");
                throw new CoflnetException("could_not_load", $"Could not load new items from {days} days");
            }
            existing = new HashSet<string>(items);
            State.IntroductionAge[days] = existing;
        }
        return existing;
    }

    public async Task UpdateState(FilterState newState)
    {
        if (updateLock.CurrentCount == 0)
        {
            return;
        }
        try
        {
            await updateLock.WaitAsync();
            UpdateState(newState, State);
        }
        finally
        {
            updateLock.Release();
        }
    }

    private static void UpdateState(FilterState newState, FilterState local)
    {
        var properties = typeof(FilterState).GetProperties();
        foreach (var property in properties)
        {
            if (property.Name == nameof(FilterState.itemCategories))
            {
                continue;
            }
            if (property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(HashSet<>))
            {
                var localSet = (HashSet<string>)property.GetValue(local);
                var newSet = (HashSet<string>)property.GetValue(newState);
                localSet.Clear();
                foreach (var item in newSet)
                {
                    localSet.Add(item);
                }
            }
            else if (property.PropertyType.IsGenericType && property.PropertyType.GetGenericTypeDefinition() == typeof(ConcurrentDictionary<,>))
            {
                var localDict = (ConcurrentDictionary<int, HashSet<string>>)property.GetValue(local);
                var newDict = (ConcurrentDictionary<int, HashSet<string>>)property.GetValue(newState);
                foreach (var item in newDict)
                {
                    localDict[item.Key] = new HashSet<string>(item.Value);
                }
            }
            else
            {
                property.SetValue(local, property.GetValue(newState));
            }
        }
        // manually update item categories
        foreach (var item in newState.itemCategories)
        {
            // swap instead of mutating so concurrent readers never see a half updated set
            local.itemCategories[item.Key] = new HashSet<string>(item.Value);
        }
    }

    public record MayorResponse(
       [property: JsonProperty("success")] bool success,
       [property: JsonProperty("lastUpdated")] long lastUpdated,
       [property: JsonProperty("mayor")] Mayor mayor,
        [property: JsonProperty("current")] Current current
   );

    public record Current(
         [property: JsonProperty("year")] int year,
         [property: JsonProperty("candidates")] IReadOnlyList<Candidate> candidates
     );

    public record Candidate(
       [property: JsonProperty("key")] string key,
       [property: JsonProperty("name")] string name,
       [property: JsonProperty("perks")] IReadOnlyList<Perk> perks,
       [property: JsonProperty("votes")] int votes
   );

    public record Mayor(
        [property: JsonProperty("key")] string key,
        [property: JsonProperty("name")] string name,
        [property: JsonProperty("perks")] IReadOnlyList<Perk> perks,
        [property: JsonProperty("minister")] Minister minister
    );
    public record Minister(
        [property: JsonProperty("key")] string key,
        [property: JsonProperty("name")] string name,
        [property: JsonProperty("perk")] Perk perk
    );

    public record Perk(
        [property: JsonProperty("name")] string name,
        [property: JsonProperty("description")] string description,
        [property: JsonProperty("minister")] bool minister
    );
}
