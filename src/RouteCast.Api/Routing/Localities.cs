using System.Globalization;
using RouteCast.Domain.Routing;

namespace RouteCast.Api.Routing;

public static class Localities
{
    private const double MaxMeters = 60_000;
    private sealed record Seat(string Name, Position Point);
    private static readonly Lazy<ILookup<(int, int), Seat>> Seats = new(Load);

    private static (int, int) Cell(Position p) => ((int)Math.Floor(p.Latitude), (int)Math.Floor(p.Longitude));

    private static ILookup<(int, int), Seat> Load()
    {
        using var reader = new StreamReader(typeof(Localities).Assembly.GetManifestResourceStream("municipalities.csv")!);
        var seats = new List<Seat>();
        while (reader.ReadLine() is { } line)
        {
            var parts = line.Split(';');
            seats.Add(new(parts[0], new(double.Parse(parts[2], CultureInfo.InvariantCulture), double.Parse(parts[3], CultureInfo.InvariantCulture))));
        }
        return seats.ToLookup(s => Cell(s.Point));
    }

    public static string? Near(Position point)
    {
        var (row, column) = Cell(point);
        return (from r in Enumerable.Range(row - 1, 3)
                from c in Enumerable.Range(column - 1, 3)
                from seat in Seats.Value[(r, c)]
                let meters = RouteSegmenter.Distance(point, seat.Point)
                where meters < MaxMeters
                orderby meters
                select seat.Name).FirstOrDefault();
    }

    public static string? Between(Position start, Position end) => (Near(start), Near(end)) switch
    {
        (null, var to) => to,
        (var from, null) => from,
        var (from, to) => from == to ? from : $"{from} – {to}"
    };
}
