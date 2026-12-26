using Xunit;
using RouteCast.Domain.Routing;

namespace RouteCast.Domain.Tests.Routing;

public class DrivingScheduleTests
{
    private static readonly DateTimeOffset Departure = new(2026, 12, 31, 23, 30, 0, TimeSpan.FromHours(-3));

    [Theory]
    [InlineData(-1, false)]
    [InlineData(0, false)]
    [InlineData(1, true)]
    public void MidnightAndContinuousLimit(int extraTicks, bool warning)
    {
        var first = TimeSpan.FromMinutes(40);
        var second = TimeSpan.FromMinutes(290) + TimeSpan.FromTicks(extraTicks);
        var plan = DrivingSchedule.WithoutStops(Departure, [first, second]);
        Assert.Equal(warning, plan.ExceedsContinuousLimit);
        Assert.Equal(first + second, plan.DrivingDuration);
        Assert.True(Departure.EqualsExact(plan.Passages[0].Start));
        Assert.True((Departure + first).EqualsExact(plan.Passages[0].End));
        Assert.True(plan.Passages[0].End.EqualsExact(plan.Passages[1].Start));
        Assert.Equal(2027, plan.Arrival.Year);
        Assert.True((Departure + first + second).EqualsExact(plan.Arrival));
        Assert.Equal(plan.Arrival, plan.Passages[^1].End);
    }

    [Fact]
    public void RequiresPositiveDrivingTime()
    {
        Assert.Throws<ArgumentException>(() => DrivingSchedule.WithoutStops(Departure, []));
        foreach (int ticks in new[] { 0, -1 })
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                DrivingSchedule.WithoutStops(Departure, [TimeSpan.FromTicks(ticks)]));
    }
}
