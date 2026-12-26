using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using Xunit;
using static RouteCast.Domain.Routing.JourneyActivity;

namespace RouteCast.Domain.Tests.Routing;

public class JourneyPlannerTests
{
    private static readonly DateTimeOffset Arrival = new(2027, 1, 1, 1, 0, 0, TimeSpan.FromHours(-3));
    private static readonly TimeSpan Tick = TimeSpan.FromTicks(1);
    private static TimeSpan Hours(double hours) => TimeSpan.FromHours(hours);
    private static JourneyPlan Plan(TimeSpan duration, bool meal = false, double limit = 10) =>
        DrivingSchedule.WithStops(Arrival, Arrival.AddDays(-7), [duration], meal, Hours(limit));

    [Theory]
    [InlineData(1)]
    [InlineData(5.49)]
    public void NoTerminalStop(double hours)
    {
        var plan = Plan(Hours(hours), true);
        Assert.Equal(Driving, Assert.Single(plan.Events).Activity);
        Assert.True(plan.MealUnscheduled);
        Assert.Contains("descanso anterior", plan.Advisory);
        Assert.Contains("carga e descarga", plan.Advisory);
        Assert.Equal(Arrival - Hours(hours), plan.Departure);
    }

    [Fact]
    public void TickAfterContinuousLimitSplitsOnePassage()
    {
        var plan = Plan(Hours(5.5) + Tick);
        Assert.Equal(new[] { Driving, Break, Driving }, plan.Events.Select(e => e.Activity));
        Assert.Equal(TimeSpan.FromMinutes(329), plan.Events[1].DrivingOffset);
        Assert.Equal(TimeSpan.FromMinutes(329), plan.Events[2].DrivingOffset);
        Assert.Equal(TimeSpan.FromMinutes(1) + Tick, plan.Events[2].End - plan.Events[2].Start);
        Assert.Equal(Hours(6) + Tick, plan.Passages[0].End - plan.Passages[0].Start);
        Assert.True(plan.Events[^1].End.EqualsExact(Arrival));
        Assert.True(plan.Passages[0].Start.EqualsExact(Arrival - Hours(6) - Tick));
    }

    [Fact]
    public void ExactlyAtLimitIncludesBreakBeforeThreshold()
    {
        Assert.Single(Plan(Hours(5.5) - Tick).Events);
        var plan = Plan(Hours(5.5));
        Assert.Equal(Break, plan.Events[1].Activity);
        Assert.Equal(TimeSpan.FromMinutes(329), plan.Events[1].DrivingOffset);
        Assert.Equal(Hours(6), Arrival - plan.Departure);
        Assert.Equal(Hours(5.5), plan.DrivingDuration);
    }

    [Theory]
    [InlineData(false, 30)]
    [InlineData(true, 60)]
    public void StopBetweenSegmentsAndReferenceByInstant(bool meal, int minutes)
    {
        var start = Arrival - Hours(6) - TimeSpan.FromMinutes(minutes);
        var plan = DrivingSchedule.WithStops(Arrival, start.ToUniversalTime(), [Hours(2), TimeSpan.FromMinutes(209), TimeSpan.FromMinutes(31)], meal);
        Assert.Equal(JourneyStatus.Feasible, plan.Status);
        Assert.Equal(2026, plan.Passages[0].Start.Year);
        Assert.Equal(Arrival.Offset, plan.Passages[0].Start.Offset);
        var stop = Assert.Single(plan.Events, e => e.Activity != Driving);
        Assert.Equal(meal ? Meal : Break, stop.Activity);
        Assert.Equal(1, stop.SegmentIndex);
        Assert.Equal(TimeSpan.FromMinutes(209), stop.DrivingOffset);
        Assert.Equal(plan.Passages[1].End, stop.Start);
        Assert.Equal(plan.Passages[2].Start, stop.End);
        Assert.Equal(TimeSpan.FromMinutes(minutes), stop.End - stop.Start);
        Assert.False(plan.MealUnscheduled);
        Assert.Equal(JourneyStatus.DepartureInPast,
            DrivingSchedule.WithStops(Arrival, start + Tick, [Hours(6)], meal).Status);
    }

    [Theory]
    [InlineData(false, 9.5)]
    [InlineData(true, 9)]
    public void DailyBudgetIncludesStops(bool meal, double driving)
    {
        var exact = Plan(Hours(driving), meal);
        Assert.Equal(Arrival - Hours(10), exact.Departure);
        Assert.DoesNotContain(exact.Events, e => e.Activity == DailyRest);
        var extra = Plan(Hours(driving) + Tick, meal);
        Assert.Equal(Arrival - Hours(21) - Tick, extra.Departure);
        Assert.Equal(DailyRest, extra.Events[^2].Activity);
        Assert.Equal(Tick, extra.Events[^1].End - extra.Events[^1].Start);
    }

    [Theory]
    [InlineData(5.5, false)]
    [InlineData(6, false)]
    [InlineData(6.5, true)]
    public void RestReplacesStopWhenNoDrivingFits(double limit, bool meal)
    {
        var plan = Plan(Hours(6), meal, limit);
        Assert.Equal(new[] { Driving, DailyRest, Driving }, plan.Events.Select(e => e.Activity));
        Assert.Equal(meal, plan.MealUnscheduled);
        Assert.Equal(Hours(17), Arrival - plan.Departure);
    }

    [Theory]
    [InlineData(4, false)]
    [InlineData(10, true)]
    [InlineData(13, false)]
    [InlineData(20, true)]
    public void MultiDayConservationAndResets(double limit, bool meal)
    {
        var plan = Plan(Hours(40) + Tick, meal, limit);
        Assert.Equal(JourneyStatus.Feasible, plan.Status);
        Assert.Equal(meal ? 1 : 0, plan.Events.Count(e => e.Activity == Meal));
        Assert.True(plan.Events.Count(e => e.Activity == DailyRest) >= 3);
        var cursor = plan.Departure!.Value;
        TimeSpan duty = default, continuous = default, driven = default;
        foreach (var e in plan.Events)
        {
            Assert.Equal(cursor, e.Start);
            Assert.Equal(driven, e.DrivingOffset);
            var duration = e.End - e.Start;
            Assert.True(duration > TimeSpan.Zero);
            cursor = e.End;
            if (e.Activity == DailyRest)
            {
                Assert.Equal(Hours(11), duration);
                duty = continuous = TimeSpan.Zero;
                continue;
            }
            duty += duration;
            Assert.True(duty <= Hours(Math.Min(limit, 13)));
            if (e.Activity == Driving)
            {
                driven += duration;
                continuous += duration;
                Assert.True(continuous < Hours(5.5));
            }
            else
            {
                Assert.Equal(TimeSpan.FromMinutes(329), continuous);
                Assert.Equal(e.Activity == Meal ? Hours(1) : Hours(.5), duration);
                continuous = TimeSpan.Zero;
            }
        }
        Assert.True(cursor.EqualsExact(Arrival));
        Assert.Equal(Hours(40) + Tick, driven);
        Assert.Equal(driven, plan.DrivingDuration);
    }

    [Fact]
    public void SevenDayHorizonIncludesRest()
    {
        var exact = Plan(Hours(87), false, 11.5);
        Assert.Equal(Arrival.AddDays(-7), exact.Departure);
        var longer = Plan(Hours(87) + Tick, false, 11.5);
        Assert.Equal(JourneyStatus.BeyondSevenDays, longer.Status);
        Assert.Empty(longer.Events);
        Assert.Null(longer.Departure);
    }

    [Fact]
    public void OnlyDrivingContributesToExposure()
    {
        var plan = DrivingSchedule.WithStops(Arrival, Arrival.AddDays(-2), [Hours(10), Hours(2)]);
        var risk = RouteRiskCalculator.Calculate(plan.DrivingEvents
            .Select(e => new SegmentRiskExposure(e.SegmentIndex == 0 ? RiskLevel.Low : RiskLevel.Moderate,
                e.End - e.Start)));
        Assert.Equal(Hours(12), risk.TotalDrivingDuration);
        Assert.Equal(Hours(2), risk.ExposedDrivingDuration);
        Assert.Equal(29m, risk.RiskIndex);
        Assert.Equal(Hours(23.5), Arrival - plan.Departure);
    }

    [Fact]
    public void DefaultBudgetAndRestAtSegmentBoundary()
    {
        var plan = DrivingSchedule.WithStops(Arrival, Arrival.AddDays(-2), [Hours(9.5), Hours(5.5)]);
        var rest = Assert.Single(plan.Events, e => e.Activity == DailyRest);
        Assert.Equal(0, rest.SegmentIndex);
        Assert.Equal(Hours(9.5), rest.DrivingOffset);
        Assert.Equal(plan.Passages[0].End, rest.Start);
        Assert.Equal(plan.Passages[1].Start, rest.End);
        Assert.Equal(Hours(10), rest.Start - plan.Departure);
        Assert.Equal(Hours(6), Arrival - rest.End);
        Assert.Equal(TimeSpan.FromMinutes(329), plan.Events[^1].DrivingOffset);
        Assert.Equal(TimeSpan.FromMinutes(1), Arrival - plan.Events[^1].Start);
    }

    [Fact]
    public void LargeConfiguredLimitReservesRestInFirstWindow()
    {
        var plan = Plan(Hours(12) + Tick, false, 20);
        var rest = Assert.Single(plan.Events, e => e.Activity == DailyRest);
        Assert.Equal(Hours(13), rest.Start - plan.Departure);
        Assert.Equal(Hours(24), rest.End - plan.Departure);
        Assert.Equal(Tick, Arrival - rest.End);
    }

    [Fact]
    public void RejectInvalidInputs()
    {
        Assert.Throws<ArgumentNullException>(() => DrivingSchedule.WithStops(Arrival, Arrival, null!));
        Assert.Throws<ArgumentException>(() => DrivingSchedule.WithStops(Arrival, Arrival, []));
        foreach (var invalid in new[] { TimeSpan.Zero, -Tick })
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => Plan(invalid));
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                DrivingSchedule.WithStops(Arrival, Arrival, [Tick], dailyLimit: invalid));
        }
    }

    [Fact]
    public void ValidateEntireInputAndExposeEffectiveBudget()
    {
        var plan = DrivingSchedule.WithStops(Arrival, Arrival, [Tick], dailyLimit: TimeSpan.MaxValue);
        Assert.True(plan.LimitedByDailyRest);
        Assert.Equal(Hours(13), plan.EffectiveDailyLimit);
        Assert.Equal(Tick, DrivingSchedule.WithStops(Arrival, Arrival, [Tick], dailyLimit: Tick).EffectiveDailyLimit);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DrivingSchedule.WithStops(Arrival, Arrival, [TimeSpan.MaxValue, -Tick]));
        Assert.Throws<ArgumentException>(() =>
            DrivingSchedule.WithStops(Arrival, Arrival, [Tick, Tick], maxSegments: 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            DrivingSchedule.WithStops(DateTimeOffset.MinValue, Arrival, [Tick]));
    }
}
