using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace Coflnet.Sky.Commands.Shared
{
    /// <summary>
    /// Supplies the cost to craft one unit of an item, used to cap implausible auction prices.
    /// </summary>
    public interface ICraftCostProvider
    {
        /// <summary>Craft cost of one unit, null when not craftable or unknown</summary>
        Task<double?> GetUnitCraftCost(string itemTag);
    }

    /// <summary>
    /// Use SkyCrafts' published unit costs. Live acquisition plans call back into
    /// auction pricing, so requesting one here would recursively request its own cap.
    /// </summary>
    public class CraftCostProvider(HttpClient client, string baseUrl) : ICraftCostProvider
    {
        private record UnitCost(double? Cost, DateTime LastUpdated);
        private readonly object gate = new();
        private Task<Dictionary<string, UnitCost>> snapshot;
        private DateTime refreshAt;

        /// <inheritdoc />
        public async Task<double?> GetUnitCraftCost(string itemTag)
        {
            if (string.IsNullOrEmpty(itemTag) || string.IsNullOrWhiteSpace(baseUrl))
                return null;
            Task<Dictionary<string, UnitCost>> current;
            lock (gate)
            {
                if (snapshot == null || snapshot.IsCompleted && DateTime.UtcNow >= refreshAt)
                    snapshot = Load();
                current = snapshot;
            }
            var costs = await current;
            if (costs.TryGetValue(itemTag, out var item) && item?.Cost is > 0
                && double.IsFinite(item.Cost.Value) && item.LastUpdated >= DateTime.UtcNow.AddMinutes(-30))
                return item.Cost;
            return null;
        }

        private async Task<Dictionary<string, UnitCost>> Load()
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            try
            {
                var costs = await client.GetFromJsonAsync<Dictionary<string, UnitCost>>(
                    $"{baseUrl.TrimEnd('/')}/Crafts/unit-costs", timeout.Token);
                refreshAt = DateTime.UtcNow.AddMinutes(5);
                return costs ?? new();
            }
            catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException)
            {
                refreshAt = DateTime.UtcNow.AddMinutes(1);
                return new();
            }
        }
    }
}
