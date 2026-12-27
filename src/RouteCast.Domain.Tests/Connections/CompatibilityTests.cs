using RouteCast.Api.Connections;
using RouteCast.Domain.Connections;
using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;
using Xunit;

namespace RouteCast.Domain.Tests.Connections;

public class CompatibilityTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 28, 8, 0, 0, TimeSpan.Zero);
    private static readonly Space Truck = new(5000, 20, VehicleBodyType.Closed, false);
    private static readonly Crossing Passage = new(20_000, 0, TimeSpan.FromHours(1), TimeSpan.FromHours(5), Start.AddHours(1));
    private static readonly ObservedRisk Calm = new(RiskLevel.Low, TimeSpan.FromHours(6), TimeSpan.Zero, 0);

    private static Load Cargo(CargoCategory category = CargoCategory.General, decimal kg = 5000, decimal volume = 20) =>
        new(kg, volume, category, Registration.Defaults(category), Start.AddHours(1), Start.AddHours(1));

    [Fact]
    public void AcceptsEveryCriterionAtItsLimit() => Assert.Null(Compatibility.Check(Truck, Cargo(), Passage, Calm));

    [Fact]
    public void RejectsWhatPassesEachLimit()
    {
        Assert.Equal(Mismatch.Route, Compatibility.Check(Truck, Cargo(), Passage with { PickupMeters = 20_001 }, Calm));
        Assert.Equal(Mismatch.Route, Compatibility.Check(Truck, Cargo(), Passage with { DeliveryMeters = 20_001 }, Calm));
        Assert.Equal(Mismatch.Direction, Compatibility.Check(Truck, Cargo(), Passage with { DeliveryDriving = Passage.PickupDriving }, Calm));
        Assert.Equal(Mismatch.Date, Compatibility.Check(Truck, Cargo(), Passage with { PickupAt = Passage.PickupAt.AddSeconds(1) }, Calm));
        Assert.Equal(Mismatch.Date, Compatibility.Check(Truck, Cargo(), Passage with { PickupAt = Passage.PickupAt.AddSeconds(-1) }, Calm));
        Assert.Equal(Mismatch.Capacity, Compatibility.Check(Truck, Cargo(kg: 5000.1m), Passage, Calm));
        Assert.Equal(Mismatch.Capacity, Compatibility.Check(Truck, Cargo(volume: 20.1m), Passage, Calm));
        Assert.Equal(Mismatch.Risk, Compatibility.Check(Truck, Cargo(), Passage, Calm with { Maximum = RiskLevel.Critical }));
        Assert.Equal(Mismatch.Risk, Compatibility.Check(Truck, Cargo(), Passage, Calm with { Maximum = null }));
        Assert.Null(Compatibility.Check(Truck, Cargo(), Passage, Calm with { Maximum = RiskLevel.High }));
    }

    [Theory]
    [InlineData(CargoCategory.Refrigerated, VehicleBodyType.Closed, false, false)]
    [InlineData(CargoCategory.Refrigerated, VehicleBodyType.Closed, true, true)]
    [InlineData(CargoCategory.Grain, VehicleBodyType.Open, false, false)]
    [InlineData(CargoCategory.Grain, VehicleBodyType.TarpCovered, false, true)]
    [InlineData(CargoCategory.Fragile, VehicleBodyType.Open, false, true)]
    public void VehicleMustProtectTheCargo(CargoCategory category, VehicleBodyType body, bool refrigerated, bool accepted) =>
        Assert.Equal(accepted, Compatibility.Check(Truck with { Body = body, Refrigerated = refrigerated }, Cargo(category), Passage, Calm) == null);

    [Fact]
    public void ScoreFavorsShortDetourFullTruckAndLowRisk()
    {
        var direct = Passage with { PickupMeters = 0 };
        Assert.Equal(100, Compatibility.Score(Truck, Cargo(), direct, 0));
        Assert.True(Compatibility.Score(Truck, Cargo(), Passage, 0) < 100);
        Assert.True(Compatibility.Score(Truck, Cargo(kg: 2500, volume: 5), direct, 0) < 100);
        Assert.True(Compatibility.Score(Truck, Cargo(), direct, 40) < 100);
        Assert.Equal(40_000, Compatibility.DetourMeters(Passage));
        Assert.Equal(.5m, Compatibility.Utilization(Truck, Cargo(kg: 1000, volume: 10)));
    }

    [Fact]
    public void RiskFollowsTheCargoOfTheDemand()
    {
        Exposure[] route = [new(TimeSpan.FromHours(3), RoadType.Divided, [new(12, 10, 5000, 25, 15)]),
            new(TimeSpan.FromHours(1), RoadType.Divided, [new(0, 10, 5000, 25, 15)])];
        var open = new VehicleRiskProfile(VehicleBodyType.Open, false);
        var general = CargoRisk.Assess(route, open, Registration.Defaults(CargoCategory.General));
        var livestock = CargoRisk.Assess(route, open, Registration.Defaults(CargoCategory.Livestock));
        Assert.Equal((RiskLevel.High, 68m), (general.Maximum!.Value, general.Index!.Value));
        Assert.Equal(RiskLevel.Critical, livestock.Maximum);
    }

    [Fact]
    public void PassageIncludesStopsBeforeThePoint()
    {
        Halt[] stops = [new(Start.AddHours(5), Start.AddHours(5.5)), new(Start.AddHours(10), Start.AddHours(21))];
        Assert.Equal(Start.AddHours(4), CargoRisk.PassageAt(Start, TimeSpan.FromHours(4), stops));
        Assert.Equal(Start.AddHours(6.5), CargoRisk.PassageAt(Start, TimeSpan.FromHours(6), stops));
        Assert.Equal(Start.AddHours(22.5), CargoRisk.PassageAt(Start, TimeSpan.FromHours(11), stops));
    }

    [Fact]
    public void FreePlanConnectsOncePerMonth()
    {
        Assert.True(ConnectionPolicy.CanConnect("Free", 0));
        Assert.False(ConnectionPolicy.CanConnect("Free", 1));
        Assert.True(ConnectionPolicy.CanConnect("Intermediate", 500));
        Assert.Equal(OpportunityStatus.Expired, ConnectionPolicy.Current(OpportunityStatus.Interested, Start, Start));
        Assert.Equal(OpportunityStatus.Suggested, ConnectionPolicy.Current(OpportunityStatus.Suggested, Start.AddSeconds(1), Start));
        Assert.Equal(OpportunityStatus.Connected, ConnectionPolicy.Current(OpportunityStatus.Connected, Start, Start));
    }

    [Theory]
    [InlineData("Rua das Flores, 10, Centro, Goiânia, GO", "Goiânia, GO")]
    [InlineData("Brasília Shopping, SCN Quadra 5 Bloco A, Brasília - DF, 70715-900, Brasil", "Brasília, DF")]
    [InlineData("Galpão da empresa", "Local informado após o aceite")]
    public void HidesTheAddressBeforeAcceptance(string label, string shown) => Assert.Equal(shown, ConnectionService.Locality(label));
}
