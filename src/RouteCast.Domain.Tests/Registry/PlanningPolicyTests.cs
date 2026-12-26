using RouteCast.Domain.Planning;
using RouteCast.Domain.Risk;
using Xunit;

namespace RouteCast.Domain.Tests.Registry;

public class PlanningPolicyTests
{
    [Fact]
    public void CalendarUsesSaoPauloMidnight()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Sao_Paulo");
        var midnight = new DateTimeOffset(2027, 1, 1, 3, 0, 0, TimeSpan.Zero);
        Assert.Equal(202612, PlanningPolicy.Month(midnight.AddTicks(-1), zone));
        Assert.Equal(202701, PlanningPolicy.Month(midnight, zone));
    }

    [Theory]
    [InlineData("Free", 4, true)]
    [InlineData("Free", 5, false)]
    [InlineData("Intermediate", 49, true)]
    [InlineData("Intermediate", 50, false)]
    [InlineData("Scalable", 50, true)]
    public void Limit(string plan, int used, bool allowed) =>
        Assert.Equal(allowed, PlanningPolicy.CanReserve(plan, used));

    [Fact]
    public void EssentialGapsBlockScheduling()
    {
        var now = DateTimeOffset.UnixEpoch;
        Assert.False(PlanningPolicy.CanSchedule("Intermediate", false, false, RiskLevel.Low, true, true, true,
            now.AddHours(1), now));
        Assert.False(PlanningPolicy.CanSchedule("Intermediate", true, true, RiskLevel.Low, true, true, true,
            now.AddHours(1), now));
        Assert.False(PlanningPolicy.CanCancel(PlanStatus.Completed));
        Assert.False(PlanningPolicy.CanCancel(PlanStatus.InProgress));
        Assert.True(PlanningPolicy.CanCancel(PlanStatus.Alert));
    }
}
