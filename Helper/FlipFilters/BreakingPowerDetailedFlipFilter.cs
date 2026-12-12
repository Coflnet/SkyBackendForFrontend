using System;
using System.Linq.Expressions;
using Coflnet.Sky.Filter;

namespace Coflnet.Sky.Commands.Shared;

/// <summary>
/// Matches mining tools (pickaxes, drills, gauntlets) by the breaking power in their lore.
/// A plain number is the minimum, eg 7 matches every tool with breaking power 7 or higher.
/// </summary>
public class BreakingPowerDetailedFlipFilter : NumberDetailedFlipFilter
{
    private const int MaxBreakingPower = 20;

    public override object[] Options => [1, MaxBreakingPower];

    public override FilterType FilterType => FilterType.NUMERICAL | FilterType.HIGHER | FilterType.RANGE;

    public override Expression<Func<FlipInstance, bool>> GetExpression(FilterContext filters, string content)
    {
        DiHandler.GetService<FilterStateService>().EnsureBreakingPowerLoaded().Wait();
        if (int.TryParse(content, out var min))
            return ExpressionMinMax(GetSelector(filters), min, int.MaxValue);
        return base.GetExpression(filters, content);
    }

    protected override Expression<Func<FlipInstance, double>> GetSelector(FilterContext filters)
    {
        var service = DiHandler.GetService<FilterStateService>();
        return flip => service.GetBreakingPower(flip.Auction.Tag);
    }
}
