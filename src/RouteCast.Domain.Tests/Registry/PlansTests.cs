using RouteCast.Domain.Planning;
using Xunit;

namespace RouteCast.Domain.Tests.Registry;

public class PlansTests
{
    [Theory]
    [InlineData("Free", 3, null)]
    [InlineData("Free", 4, "UsageNear")]
    [InlineData("Free", 5, "UsageReached")]
    [InlineData("Intermediate", 40, "UsageNear")]
    [InlineData("Scalable", 41, null)]
    [InlineData("Scalable", 50, "UsageReached")]
    [InlineData("Scalable", 51, "UsageExcess")]
    [InlineData("Scalable", 52, null)]
    public void ManagersAreWarnedOncePerMark(string plan, int used, string? notice) => Assert.Equal(notice, Plans.Find(plan)!.Notice(used));

    [Fact]
    public void PricesFollowTheProposal()
    {
        Assert.Equal([0, 14990, 17990], Plans.All.Select(p => p.MonthlyCents));
        Assert.Equal([5, 50, 50], Plans.All.Select(p => p.Routes));
        Assert.Equal([null, null, 220], Plans.All.Select(p => p.ExcessCents));
        Assert.False(Plans.Scalable.IsExcess(49));
        Assert.True(Plans.Scalable.IsExcess(50));
        Assert.Null(Plans.Find("Outro"));
    }
}
