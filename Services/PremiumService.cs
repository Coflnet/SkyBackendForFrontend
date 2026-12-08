using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using Google.Apis.Auth;
using Coflnet.Sky.Core;
using System.Threading.Tasks;
using Coflnet.Payments.Client.Api;
using Coflnet.Sky.McConnect.Api;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Configuration;

namespace Coflnet.Sky.Commands.Shared
{
    public class PremiumService
    {
        static string premiumPlanName;
        static string testpremiumPlanName;
        static string premiumPlusSlug;
        static string starterPremiumSlug;
        static string preApiSlug;

        private UserApi userApi;
        private readonly IConnectApi connectApi;
        private readonly MemoryCache verifiedUuids = new(new MemoryCacheOptions { SizeLimit = 10_000 });

        public PremiumService(UserApi userApi, IConfiguration config, IConnectApi connectApi = null)
        {
            this.userApi = userApi;
            this.connectApi = connectApi;
            premiumPlanName = GetRequired(config, "PRODUCTS:PREMIUM");
            testpremiumPlanName = GetRequired(config, "PRODUCTS:TEST_PREMIUM");
            premiumPlusSlug = GetRequired(config, "PRODUCTS:PREMIUM_PLUS");
            starterPremiumSlug = GetRequired(config, "PRODUCTS:STARTER_PREMIUM");
            preApiSlug = GetRequired(config, "PRODUCTS:PRE_API");

            static string GetRequired(IConfiguration config, string key)
            {
                return config[key] ?? throw new Exception($"Required setting {key} isn't configured");
            }
        }

        public GoogleJsonWebSignature.Payload ValidateToken(string token)
        {
            try
            {
                var client = GoogleJsonWebSignature.ValidateAsync(token);
                client.Wait();
                var tokenData = client.Result;
                Console.WriteLine("google user: " + tokenData.Name);
                return tokenData;
            }
            catch (Exception e)
            {
                throw new CoflnetException("invalid_token", $"{e.InnerException.Message}");
            }
        }

        public async Task<DateTime> ExpiresWhen(int userId, bool includeVerifiedAccounts = false)
        {
            return await ExpiresWhen(userId.ToString(), includeVerifiedAccounts);
        }

        /// <param name="userId">the account to check</param>
        /// <param name="includeVerifiedAccounts">also count premium shared with a minecraft account the user verified.
        /// Meant for the website, the mod only grants it to the connected minecraft account</param>
        public async Task<(AccountTier?, DateTime)> GetCurrentTier(string userId, bool includeVerifiedAccounts = false)
        {
            if(string.IsNullOrEmpty(userId))
                return (AccountTier.NONE, DateTime.UtcNow + TimeSpan.FromMinutes(3));
            try
            {
                if (GoogleUser.EveryoneIsPremium)
                    return (AccountTier.PREMIUM_PLUS, DateTime.UtcNow + TimeSpan.FromDays(30));
                var slugs = new List<string>() { premiumPlanName, premiumPlusSlug, starterPremiumSlug, preApiSlug, "test-premium" };
                var results = await Task.WhenAll((await LookupUuids(userId, includeVerifiedAccounts)).Select(uuid =>
                    userApi.UserUserIdOwnsUntilPostAsync(userId, minecraftUuid: uuid, requestBody: slugs)));
                var owns = results.SelectMany(result => result).GroupBy(entry => entry.Key)
                    .ToDictionary(group => group.Key, group => group.Max(entry => entry.Value));
                if (owns.TryGetValue(preApiSlug, out DateTime end) && end > DateTime.UtcNow)
                    return (AccountTier.SUPER_PREMIUM, end);
                if (owns.TryGetValue(premiumPlusSlug, out end) && end > DateTime.UtcNow)
                    return (AccountTier.PREMIUM_PLUS, end);
                if ((owns.TryGetValue(premiumPlanName, out end) || owns.TryGetValue("test-premium", out end)) && end > DateTime.UtcNow)
                    return (AccountTier.PREMIUM, end);
                if (owns.TryGetValue(starterPremiumSlug, out end) && end > DateTime.UtcNow)
                    return (AccountTier.STARTER_PREMIUM, end);
            }
            catch (Exception e)
            {
                dev.Logger.Instance.Error(e, "retrieving premium status for " + userId);
                return (null, DateTime.UtcNow + TimeSpan.FromMinutes(10));
            }
            return (AccountTier.NONE, DateTime.UtcNow + TimeSpan.FromHours(3));
        }

        public async Task<DateTime> ExpiresWhen(string userId, bool includeVerifiedAccounts = false)
        {
            if (GoogleUser.EveryoneIsPremium)
                return DateTime.UtcNow + TimeSpan.FromDays(30);
            var slugs = new List<string>() { premiumPlanName, testpremiumPlanName };
            var results = await Task.WhenAll((await LookupUuids(userId, includeVerifiedAccounts)).Select(uuid =>
                userApi.UserUserIdOwnsLongestPostAsync(userId, minecraftUuid: uuid, requestBody: slugs)));
            return results.Max();
        }
        public async Task<bool> HasPremium(int userId, bool includeVerifiedAccounts = false)
        {
            return (await ExpiresWhen(userId, includeVerifiedAccounts)) > DateTime.UtcNow;
        }

        /// <summary>
        /// The uuids to ask payments for, once each. A lookup with a uuid also contains everything the user
        /// has without one, so a single lookup without uuid is only needed if there is none.
        /// </summary>
        private async Task<string[]> LookupUuids(string userId, bool includeVerifiedAccounts)
        {
            var uuids = includeVerifiedAccounts ? await GetVerifiedUuids(userId) : Array.Empty<string>();
            return uuids.Length > 0 ? uuids : new string[] { null };
        }

        /// <summary>
        /// Uuids of the minecraft accounts the user verified, empty if they can't be loaded so the premium
        /// of the account itself keeps working without the connect service
        /// </summary>
        private async Task<string[]> GetVerifiedUuids(string userId)
        {
            if (connectApi == null)
                return Array.Empty<string>();
            if (verifiedUuids.TryGetValue(userId, out string[] cached))
                return cached;
            var uuids = Array.Empty<string>();
            var keepFor = TimeSpan.FromMinutes(2);
            try
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
                var mcUser = await connectApi.ConnectUserUserIdGetAsync(userId, cancellationToken: timeout.Token)
                    .WaitAsync(timeout.Token);
                uuids = mcUser?.Accounts?.Where(a => a.Verified).Select(a => a.AccountUuid?.Trim('"'))
                    .Where(uuid => !string.IsNullOrWhiteSpace(uuid)).Distinct().ToArray() ?? uuids;
            }
            catch (Exception e)
            {
                dev.Logger.Instance.Error(e, "loading verified minecraft accounts of " + userId);
                keepFor = TimeSpan.FromSeconds(30);
            }
            verifiedUuids.Set(userId, uuids, new MemoryCacheEntryOptions { Size = 1, AbsoluteExpirationRelativeToNow = keepFor });
            return uuids;
        }
    }
}