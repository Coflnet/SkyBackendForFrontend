using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using Coflnet.Sky.Core;

namespace Coflnet.Sky.Commands.Shared
{
    [DataContract]
    public class FlipInstance
    {
        [DataMember(Name = "median")]
        public long MedianPrice;
        [DataMember(Name = "cost")]
        public long LastKnownCost => (Auction.HighestBidAmount == 0 ? Auction.StartingBid : Auction.HighestBidAmount);
        [DataMember(Name = "uuid")]
        public string Uuid;
        [DataMember(Name = "name")]
        public string Name;
        [DataMember(Name = "sellerName")]
        public string SellerName;
        [DataMember(Name = "volume")]
        public float Volume;
        [DataMember(Name = "tag")]
        public string Tag;
        [DataMember(Name = "bin")]
        public bool Bin;
        [DataMember(Name = "sold")]
        public bool Sold { get; set; }
        [DataMember(Name = "tier")]
        public Tier Rarity { get; set; }
        [DataMember(Name = "prop")]
        public List<string> Interesting { get; set; }
        [DataMember(Name = "secondLowestBin")]
        public long? SecondLowestBin { get; set; }

        [DataMember(Name = "lowestBin")]
        public long? LowestBin;
        [DataMember(Name = "auction")]
        public SaveAuction Auction;
        [IgnoreDataMember]
        public long UId => AuctionService.Instance.GetId(this.Uuid);
        [IgnoreDataMember]
        [Newtonsoft.Json.JsonProperty]
        public long Profit
        {
            get
            {
                var targetPrice = Target;
                var cost = LastKnownCost;
                return ProfitAfterFees(targetPrice, cost, Finder);
            }
        }

        public static long ProfitAfterFees(long targetPrice, long cost, LowPricedAuction.FinderType finder = default)
        {
            // bazaar tax https://hypixelskyblock.minecraft.wiki/w/Bazaar
            float reduction = finder == LowPricedAuction.FinderType.Bazaar ? 1.25f : GetFeeRateForStartingBid(targetPrice);
            return (long)(targetPrice * (100 - reduction) / 100 - cost);
        }

        public readonly static DateTime DerpyStart = new DateTime(2024, 8, 26, 7, 15, 0);
        public readonly static DateTime AuraStart = new DateTime(2025, 11, 22);
        public readonly static DateTime AuraEnd = new DateTime(2026, 1, 19, 19, 15, 0);
        /// <summary>
        /// Percent charged for listing a BIN auction, tiers checked in game 2026-12-28, see
        /// https://hypixelskyblock.minecraft.wiki/w/Auction_House
        /// </summary>
        public static float GetListingFeeRate(long price) => price < 10_000_000 ? 1 : price < 100_000_000 ? 2 : 2.5f;

        /// <summary>
        /// Percent lost to listing and claiming
        /// </summary>
        public static float GetFeeRateForStartingBid(long targetPrice, DateTime? date = null)
        {
            date ??= DateTime.UtcNow;
            var hoursSince = (date.Value - DerpyStart).TotalHours;
            var isDerpy = (hoursSince % (124 * 24)) < 124 && hoursSince > 0;
            var isAura = date >= AuraStart && date < AuraEnd;
            var reduction = GetListingFeeRate(targetPrice);
            if (isAura)
                reduction += 1;
            // claiming costs 1% above 1M (derpy 4xes it) and always leaves the seller at least 1M
            if (targetPrice > 1_000_000)
                reduction += Math.Min(isDerpy && !isAura ? 4 : 1, 100 - 100_000_000f / targetPrice);
            return reduction;
        }

        [IgnoreDataMember]
        public long ProfitPercentage => (Profit * 100 / (LastKnownCost == 0 ? int.MaxValue : LastKnownCost));
        [IgnoreDataMember]
        public long Target
        {
            get
            {
                return (Finder == LowPricedAuction.FinderType.SNIPER ? LowestBin : MedianPrice) ?? MedianPrice;
            }
            set
            {
                if (Finder == LowPricedAuction.FinderType.SNIPER)
                {
                    LowestBin = value;
                }
                else
                {
                    MedianPrice = value;
                }
            }
        }


        [DataMember(Name = "context")]
        public Dictionary<string, string> Context { get; set; }

        [DataMember(Name = "finder")]
        public LowPricedAuction.FinderType Finder;
    }
}
