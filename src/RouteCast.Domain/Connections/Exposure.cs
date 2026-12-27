using RouteCast.Domain.Risk;

namespace RouteCast.Domain.Connections;

public sealed record Exposure(TimeSpan Driving, RoadType Road, WeatherConditions[] Weather);

public sealed record Halt(DateTimeOffset Start, DateTimeOffset End);

public static class CargoRisk
{
    public static ObservedRisk Assess(IEnumerable<Exposure> route, VehicleRiskProfile vehicle, CargoRiskProfile cargo) =>
        ObservedRisk.Aggregate(route.Select(s => (s.Driving, s.Weather
            .Max(w => SegmentRiskCalculator.Calculate(new(w, s.Road, vehicle, cargo)).OverallLevel))));

    public static DateTimeOffset PassageAt(DateTimeOffset departure, TimeSpan driving, IEnumerable<Halt> stops)
    {
        var at = departure + driving;
        foreach (var stop in stops.OrderBy(s => s.Start))
            if (stop.Start < at) at += stop.End - stop.Start;
        return at;
    }
}
