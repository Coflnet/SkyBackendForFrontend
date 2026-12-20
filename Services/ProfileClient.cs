using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Coflnet.Sky.Crafts.Client.Model;
using Microsoft.Extensions.Configuration;
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using RestSharp;

namespace Coflnet.Sky.Commands.Shared;

public interface IProfileClient
{
    Task<ProfileClient.ForgeData> GetForgeData(string playerId, string profile);
    Task<List<ProfitableCraft>> FilterProfitableCrafts(Task<List<ProfitableCraft>> craftsTask, string playerId, string profileId);
    Task<Dictionary<string, ProfileClient.CollectionElem>> GetCollectionData(string playerId, string profile);
    Task<Dictionary<string, ProfileClient.SlayerElem>> GetSlayerData(string playerId, string profile);
    Task<HashSet<string>> GetAlreadyDonatedToMuseum(string playerId, string profile, DateTime maxAge);
    Task<Dictionary<string, string>> GetProfiles(string playerId, DateTime maxAge = default);
    Task<Api.Client.Model.Member> GetProfile(string playerId, string profile, DateTime maxAge);
    Task<string> GetActiveProfileId(string playerId);
    Task<ProfileClient.GreenhouseData> GetGreenhouseData(string playerId, string profile);
}

public class ProfileClient : IProfileClient
{
    private static readonly JsonSerializerSettings ProfileJsonSettings = new() { ContractResolver = new ProfileContractResolver() };

    private RestClient profileClient = null;
    private PlayerState.Client.Api.IPlayerStateApi playerStateApi;
    private ICollectionNameResolver collectionNames;
    public ProfileClient(IConfiguration config, PlayerState.Client.Api.IPlayerStateApi playerStateApi)
        : this(config, playerStateApi, new CollectionNameResolver())
    {
    }

    public ProfileClient(IConfiguration config, PlayerState.Client.Api.IPlayerStateApi playerStateApi, ICollectionNameResolver collectionNames)
    {
        this.collectionNames = collectionNames;
        profileClient = new RestClient(config["PROFILE_BASE_URL"]);
        this.playerStateApi = playerStateApi;
    }

    public async Task<ForgeData> GetForgeData(string playerId, string profile)
    {
        var request = new RestRequest($"api/profile/{playerId}/{profile}/data/forge", Method.Get);
        var response = await profileClient.ExecuteAsync<ForgeData>(request);
        return response.Data;
    }

    public async Task<Dictionary<string, CollectionElem>> GetCollectionData(string playerId, string profile)
    {
        var collectionJson = await profileClient.ExecuteAsync(new RestRequest($"/api/profile/{playerId}/{profile}/data/collections"));
        var collection = JsonConvert.DeserializeObject<Dictionary<string, CollectionElem>>(collectionJson.Content);
        return collection;
    }

    public async Task<Dictionary<string, SlayerElem>> GetSlayerData(string playerId, string profile)
    {
        var slayerJson = await profileClient.ExecuteAsync(new RestRequest($"/api/profile/{playerId}/{profile}/data/slayers"));
        var slayer = JsonConvert.DeserializeObject<Dictionary<string, SlayerElem>>(slayerJson.Content);
        return slayer;
    }
    public async Task<HashSet<string>> GetAlreadyDonatedToMuseum(string playerId, string profile, DateTime maxAge)
    {
        var isoTime = maxAge.ToString("yyyy-MM-ddTHH:mm:ssZ");
        var museumJson = await profileClient.ExecuteAsync(new RestRequest($"/api/profile/{playerId}/{profile}/museum?maxAge={isoTime}"));
        var donated = JsonConvert.DeserializeObject<DonatedToMuseum>(museumJson.Content);
        if (donated == null)
            return new HashSet<string>();
        return [.. donated.Items.Keys];
    }

    public async Task<List<ProfitableCraft>> FilterProfitableCrafts(Task<List<ProfitableCraft>> craftsTask, string playerId, string profileId)
    {
        var collectionTask = GetCollectionData(playerId, profileId);
        var skillsTask = playerStateApi.PlayerStatePlayerIdSkillsGetAsync(Guid.Parse(playerId));
        var slayers = await GetSlayerData(playerId, profileId);
        var skills = await skillsTask;
        var collection = await collectionTask;
        var crafts = await craftsTask;
        var collectionIds = await ResolveCollectionIds(crafts, collectionNames);
        var list = new List<ProfitableCraft>();
        foreach (var item in crafts)
        {
            if (item == null)
                continue;

            if (IsNotLimitedByCollection(collection, item, collectionIds) && IsNotLimitedBySlayer(slayers, item) && IsNotLimitedBySkills(skills, item))
                list.Add(item);
        }
        return list;


        static bool IsNotLimitedBySkills(List<PlayerState.Client.Model.Skill> skills, ProfitableCraft item)
        {
            return item.ReqSkill == null
                        || item.ReqSkill.Level <= skills.FirstOrDefault(s => s.Name == item.ReqSkill.Name)?.Level;
        }

        static bool IsNotLimitedBySlayer(Dictionary<string, SlayerElem> slayers, ProfitableCraft item)
        {
            return item.ReqSlayer == null
                            || slayers.TryGetValue(item.ReqSlayer.Name.ToLower(), out SlayerElem slayerElem)
                              && slayerElem.Level.currentLevel >= item.ReqSlayer.Level;
        }

    }

    internal static async Task<Dictionary<string, string>> ResolveCollectionIds(IEnumerable<ProfitableCraft> crafts, ICollectionNameResolver resolver)
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in crafts.Where(c => c?.ReqCollection?.Name != null).Select(c => c.ReqCollection.Name).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                var id = await resolver.GetCollectionId(name);
                if (id != null)
                    ids[name] = id;
            }
            catch (Exception e)
            {
                Console.WriteLine("Could not resolve collection " + name + " " + e.Message);
            }
        }
        return ids;
    }

    /// <summary>
    /// The craft requirement holds the display name, the profile collection is keyed by collection id
    /// </summary>
    internal static bool IsNotLimitedByCollection(Dictionary<string, CollectionElem> collection, ProfitableCraft item, IReadOnlyDictionary<string, string> nameToId)
    {
        if (item.ReqCollection == null)
            return true;
        return nameToId.TryGetValue(item.ReqCollection.Name ?? "", out var id)
                    && collection.TryGetValue(id, out CollectionElem elem)
                    && elem.tier >= item.ReqCollection.Level;
    }

    public async Task<Dictionary<string, string>> GetProfiles(string playerId, DateTime maxAge = default)
    {
        var museumJson = await profileClient.ExecuteAsync(new RestRequest($"/api/profile/{playerId}?maxAge={maxAge:yyyy-MM-ddTHH:mm:ssZ}"));
        var profiles = JsonConvert.DeserializeObject<PlayerProfiles>(museumJson.Content);
        return profiles.Profiles;
    }

    public async Task<Api.Client.Model.Member> GetProfile(string playerId, string profile, DateTime maxAge)
    {
        var response = await profileClient.ExecuteAsync(new RestRequest($"/api/profile/{playerId}/{profile}?maxAge={maxAge:yyyy-MM-ddTHH:mm:ssZ}"));
        return DeserializeProfile(response.Content);
    }

    internal static Api.Client.Model.Member DeserializeProfile(string json) => JsonConvert.DeserializeObject<Api.Client.Model.Member>(json, ProfileJsonSettings);

    private sealed class ProfileContractResolver : DefaultContractResolver
    {
        protected override JsonProperty CreateProperty(MemberInfo member, MemberSerialization memberSerialization)
        {
            var property = base.CreateProperty(member, memberSerialization);
            // Profile responses may omit fields that the generated client marks as required.
            if (property.Required == Required.AllowNull)
                property.Required = Required.Default;
            return property;
        }
    }

    public async Task<string> GetActiveProfileId(string playerId)
    {
        return (await profileClient.ExecuteAsync(new RestRequest($"/api/profile/{playerId}/active"))).Content.Replace("-", "");
    }

    public async Task<GreenhouseData> GetGreenhouseData(string playerId, string profile)
    {
        var response = await profileClient.ExecuteAsync(new RestRequest($"/api/profile/{playerId}/{profile}/data/greenhouse"));
        if (!response.IsSuccessful || string.IsNullOrEmpty(response.Content))
            return new GreenhouseData();
        return JsonConvert.DeserializeObject<GreenhouseData>(response.Content) ?? new GreenhouseData();
    }

    public class PlayerProfiles
    {
        public Dictionary<string, string> Profiles;
    }

    public class ForgeData
    {
        public int HotMLevel { get; set; }
        public float QuickForgeSpeed { get; set; }
        public Dictionary<string, int> CollectionLevels { get; set; }
    }

    public class SlayerElem
    {
        public SlayerLevel Level { get; set; }
        public class SlayerLevel
        {
            public int currentLevel;
        }
    }

    public class CollectionElem
    {
        /// <summary>
        /// The collection tier/level this requires
        /// </summary>
        public int tier;
    }

    public class DonatedToMuseum
    {
        public long Value;
        public bool Appraisal;
        public Dictionary<string, object> Items;
    }

    public class GreenhouseData
    {
        public List<string> DiscoveredCrops { get; set; } = new();
    }
}

