using System;
using System.Collections.Generic;
using System.Runtime.Serialization;
using Coflnet.Sky.Core;
using AwesomeAssertions;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

public class FlipInstanceTests
{
    [TestCase()]
    public void DerpyStart()
    {
        var derpyStart = new DateTime(2024, 8, 26, 7, 15, 1);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, new DateTime(2023, 1, 1)).Should().Be(2f);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, new DateTime(2024, 8, 27)).Should().Be(5f);
        FlipInstance.GetFeeRateForStartingBid(100_000_000, new DateTime(2024, 8, 27)).Should().Be(6.5f);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, derpyStart).Should().Be(5f);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, derpyStart + TimeSpan.FromHours(123)).Should().Be(5f);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, derpyStart + TimeSpan.FromHours(124.001)).Should().Be(2f);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, new DateTime(2025, 1, 3)).Should().Be(2f);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, new DateTime(2024, 12, 29)).Should().Be(5f);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, new DateTime(2025, 5, 3)).Should().Be(5f);
        // Aura event (Nov 22, 2025 - Jan 31, 2026) adds 1% tax
        FlipInstance.GetFeeRateForStartingBid(2_000_000, new DateTime(2025, 11, 25)).Should().Be(3f);
        FlipInstance.GetFeeRateForStartingBid(100_000_000, new DateTime(2025, 11, 25)).Should().Be(4.5f);
        FlipInstance.GetFeeRateForStartingBid(2_000_000, new DateTime(2026, 2, 26)).Should().Be(2f); // after aurora ends
    }

    [TestCase(500_000, 1f, 1f)]
    [TestCase(1_000_000, 1f, 1f)]
    [TestCase(1_250_000, 1f, 2f)]
    [TestCase(9_999_999, 1f, 2f)]
    [TestCase(10_000_000, 2f, 3f)]
    [TestCase(99_999_999, 2f, 3f)]
    [TestCase(100_000_000, 2.5f, 3.5f)]
    public void FeeTiers(long price, float listing, float total)
    {
        FlipInstance.GetListingFeeRate(price).Should().Be(listing);
        FlipInstance.GetFeeRateForStartingBid(price, new DateTime(2026, 12, 28)).Should().Be(total);
    }

    [TestCase("2026-12-28")]
    [TestCase("2024-08-27")] // derpy
    public void ClaimingLeavesAtLeastOneMillion(DateTime date)
    {
        var fee = 1_005_000 * FlipInstance.GetFeeRateForStartingBid(1_005_000, date) / 100;
        fee.Should().BeApproximately(10_050 + 5_000, 1);
    }
}