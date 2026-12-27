using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;

namespace RouteCast.Domain.Connections;

public sealed record Space(decimal Kg, decimal CubicMeters, VehicleBodyType Body, bool Refrigerated);

public sealed record Load(decimal Kg, decimal CubicMeters, CargoCategory Category, CargoRiskProfile Profile,
    DateTimeOffset PickupFrom, DateTimeOffset PickupUntil);

public sealed record Crossing(double PickupMeters, double DeliveryMeters, TimeSpan PickupDriving,
    TimeSpan DeliveryDriving, DateTimeOffset PickupAt);

public enum Mismatch { Route, Direction, Date, Vehicle, Capacity, Risk }

public static class Compatibility
{
    public const double DefaultRadiusMeters = 20_000;

    public static Mismatch? Check(Space space, Load load, Crossing crossing, ObservedRisk risk,
        double radiusMeters = DefaultRadiusMeters)
    {
        if (crossing.PickupMeters > radiusMeters || crossing.DeliveryMeters > radiusMeters) return Mismatch.Route;
        if (crossing.PickupDriving >= crossing.DeliveryDriving) return Mismatch.Direction;
        if (crossing.PickupAt < load.PickupFrom || crossing.PickupAt > load.PickupUntil) return Mismatch.Date;
        if (load.Category == CargoCategory.Refrigerated && !space.Refrigerated ||
            load.Profile.RainSensitivity == SensitivityLevel.High && space.Body == VehicleBodyType.Open) return Mismatch.Vehicle;
        if (load.Kg > space.Kg || load.CubicMeters > space.CubicMeters) return Mismatch.Capacity;
        return risk.Maximum is null or RiskLevel.Critical ? Mismatch.Risk : null;
    }

    // Regra provisória: o desvio é a ida e a volta em linha reta entre a rota e os pontos de coleta e entrega.
    public static double DetourMeters(Crossing crossing) => 2 * (crossing.PickupMeters + crossing.DeliveryMeters);

    public static decimal Utilization(Space space, Load load) =>
        Math.Clamp(Math.Max(load.Kg / space.Kg, load.CubicMeters / space.CubicMeters), 0, 1);

    // Regra provisória: desvio, aproveitamento e risco têm o mesmo peso.
    public static decimal Score(Space space, Load load, Crossing crossing, decimal riskIndex,
        double radiusMeters = DefaultRadiusMeters)
    {
        var detour = 1 - (decimal)Math.Clamp(DetourMeters(crossing) / (4 * radiusMeters), 0, 1);
        return Math.Round(100 * (detour + Utilization(space, load) + 1 - riskIndex / 100) / 3, 1);
    }
}
