using RouteCast.Domain.Planning;
using Xunit;

namespace RouteCast.Domain.Tests.Registry;

public class AvailabilityTests
{
    private static readonly DateTimeOffset Day = new(2027, 1, 10, 0, 0, 0, TimeSpan.Zero);
    private static Period Trip(double from, double to) => new(Day.AddHours(from), Day.AddHours(to));

    [Theory]
    [InlineData(8, 12, 1, false)]
    [InlineData(8, 12, 2, false)]
    [InlineData(8, 12, 3, true)]
    [InlineData(10, 11, 1, false)]
    [InlineData(10, 11, 2, true)]
    [InlineData(13, 15, 1, true)]
    [InlineData(0, 6, 1, true)]
    public void UnitsLimitSimultaneousTrips(double from, double to, int units, bool fits) =>
        Assert.Equal(fits, Availability.Fits(Trip(from, to), [Trip(6, 9), Trip(8, 13)], units));

    [Fact]
    public void TripsInSequenceShareOneVehicle() =>
        Assert.Equal(1, Availability.Peak(Trip(0, 12), [Trip(0, 4), Trip(4, 8), Trip(8, 12)]));

    [Fact]
    public void RunningTripKeepsTheVehicleUntilItEnds()
    {
        Assert.Equal(Trip(2, 7), Period.Of(Day, Day.AddHours(5), Day.AddHours(2), Day.AddHours(3)));
        Assert.Equal(Trip(2, 9), Period.Of(Day, Day.AddHours(5), Day.AddHours(2), Day.AddHours(9)));
        Assert.Equal(Trip(0, 5), Period.Of(Day, Day.AddHours(5), null, Day.AddHours(9)));
    }
}
