using System.Collections.Immutable;

namespace RouteCast.Domain.Routing;

public static class RouteSegmenter
{
    public const double LimitMeters = 50_000;
    private const double Radius = 6_371_008.8;
    private const double Radians = Math.PI / 180;

    public static SegmentedRoute Split(IEnumerable<RouteSection> sections)
    {
        ArgumentNullException.ThrowIfNull(sections);
        var result = ImmutableArray.CreateBuilder<DrivingSegment>();
        var conflicts = ImmutableArray.CreateBuilder<int>();
        double provider = 0, geometry = 0;
        var gaps = ImmutableArray.CreateBuilder<int>();
        Position? previous = null;
        int index = 0;
        foreach (var section in sections)
        {
            ArgumentNullException.ThrowIfNull(section);
            if (section.Geometry.IsDefaultOrEmpty || section.Spans.IsDefault ||
                !double.IsFinite(section.ProviderMeters) || section.ProviderMeters < 0 ||
                section.Duration <= TimeSpan.Zero)
                throw new ArgumentException("Invalid section.");

            var points = section.Geometry;
            var distances = new double[points.Length];
            for (int i = 0; i < points.Length; i++)
            {
                points[i].Validate();
                if (i > 0) distances[i] = distances[i - 1] + Distance(points[i - 1], points[i]);
            }
            for (int i = 1; i < distances.Length; i++) distances[i] = Math.Round(distances[i], 6);
            var length = distances[^1];
            if (length <= 0) throw new ArgumentException("Section has no horizontal extent.");
            provider += section.ProviderMeters;
            geometry += length;
            var timing = BuildTiming(section, distances, out var inconsistent);
            if (inconsistent) conflicts.Add(index);

            if (previous is Position last && Distance(last, points[0]) > 0.000001) gaps.Add(index);
            previous = points[^1];
            int vertex = 1, timeIndex = 0;
            long previousTicks = 0;
            double start = 0;
            var first = points[0];
            foreach (var cut in DistanceCuts.Create(section, distances))
            {
                double end = cut.End;
                var part = ImmutableArray.CreateBuilder<Position>();
                part.Add(first);
                while (vertex < points.Length && distances[vertex] < end)
                {
                    if (distances[vertex] > start && distances[vertex] > distances[vertex - 1])
                        part.Add(points[vertex]);
                    vertex++;
                }
                first = end == length ? points[^1] : distances[vertex] == end ? points[vertex]
                    : Interpolate(points[vertex - 1], points[vertex], end - distances[vertex - 1]);
                part.Add(first);

                while (timing[timeIndex + 1].Meters <= start) timeIndex++;
                bool estimated = timing[timeIndex].Meters != start;
                while (timing[timeIndex + 1].Meters < end)
                    estimated |= timing[++timeIndex].Estimated;
                var a = timing[timeIndex];
                var b = timing[timeIndex + 1];
                estimated |= end != b.Meters || b.Estimated;
                long ticks = end != b.Meters
                    ? a.Ticks + (long)Math.Round((b.Ticks - a.Ticks) * ((end - a.Meters) / (b.Meters - a.Meters)))
                    : b.Ticks;
                if (ticks <= previousTicks) throw new ArgumentException("Insufficient timing resolution.");
                result.Add(new(index, part.ToImmutable(), end - start, TimeSpan.FromTicks(ticks - previousTicks),
                    inconsistent ? TimingSource.Conflict : estimated ? TimingSource.Estimated :
                        timing.Count == 2 && section.Spans.All(s => s.Duration == null)
                            ? TimingSource.Summary : TimingSource.Local,
                    cut.Slices, cut.ProviderMeters, cut.Source, cut.Interpolated));
                previousTicks = ticks;
                start = end;
            }
            index++;
        }
        if (index == 0) throw new ArgumentException("Empty route.");
        return new(result.ToImmutable(), provider, geometry, conflicts.ToImmutable())
        { DisconnectedSections = gaps.ToImmutable() };
    }

    private static List<(double Meters, long Ticks, bool Estimated)> BuildTiming(RouteSection section, double[] distances,
        out bool inconsistent)
    {
        var spans = section.Spans;
        int previous = -1;
        foreach (var span in spans)
        {
            if (span.Offset <= previous || span.Offset >= distances.Length - 1 ||
                span.Duration < TimeSpan.Zero || span.LengthMeters is double m && (m < 0 || !double.IsFinite(m)))
                throw new ArgumentException("Invalid span.");
            previous = span.Offset;
        }

        var total = section.Duration.Ticks;
        List<(double Meters, long Ticks, bool Estimated)> fallback = [(0, 0, false), (distances[^1], total, false)];
        inconsistent = false;
        if (spans.IsEmpty || spans.All(s => s.Duration is null)) return fallback;

        var intervals = spans.Select(s => (Start: distances[s.Offset], Ticks: s.Duration?.Ticks)).ToList();
        if (spans[0].Offset > 0) intervals.Insert(0, (0, null));
        intervals.Add((distances[^1], null));
        long remaining = total;
        double unknownLength = 0;
        for (int i = 0; i < intervals.Count - 1; i++)
        {
            var length = intervals[i + 1].Start - intervals[i].Start;
            if (length <= 0) inconsistent = true;
            if (intervals[i].Ticks is long ticks)
            {
                if (ticks > remaining) inconsistent = true;
                else remaining -= ticks;
            }
            else unknownLength += length;
        }
        if (inconsistent || (unknownLength == 0) != (remaining == 0))
        {
            inconsistent = true;
            return fallback;
        }

        List<(double Meters, long Ticks, bool Estimated)> anchors = [(0, 0, false)];
        double unknownCovered = 0;
        long knownTicks = 0;
        for (int i = 0; i < intervals.Count - 1; i++)
        {
            var end = intervals[i + 1].Start;
            if (intervals[i].Ticks is long ticks) knownTicks += ticks;
            else unknownCovered += end - intervals[i].Start;
            long estimated = unknownLength == 0 ? 0 : (long)Math.Round(remaining * (unknownCovered / unknownLength));
            anchors.Add((end, knownTicks + estimated, intervals[i].Ticks is null));
        }
        anchors[^1] = (distances[^1], total, anchors[^1].Estimated);
        return anchors;
    }

    public static double Distance(Position a, Position b)
    {
        double x = Math.Sin((b.Latitude - a.Latitude) * Radians / 2);
        double y = Math.Sin((b.Longitude - a.Longitude) * Radians / 2);
        double h = x * x + Math.Cos(a.Latitude * Radians) * Math.Cos(b.Latitude * Radians) * y * y;
        return 2 * Radius * Math.Asin(Math.Sqrt(Math.Clamp(h, 0, 1)));
    }

    public static Position Interpolate(Position a, Position b, double meters)
    {
        var lat = a.Latitude * Radians;
        var target = b.Latitude * Radians;
        var delta = (b.Longitude - a.Longitude) * Radians;
        var bearing = Math.Atan2(Math.Sin(delta) * Math.Cos(target),
            Math.Cos(lat) * Math.Sin(target) - Math.Sin(lat) * Math.Cos(target) * Math.Cos(delta));
        var arc = meters / Radius;
        var phi = Math.Asin(Math.Clamp(Math.Sin(lat) * Math.Cos(arc)
            + Math.Cos(lat) * Math.Sin(arc) * Math.Cos(bearing), -1, 1));
        var lon = a.Longitude + Math.Atan2(Math.Sin(bearing) * Math.Sin(arc) * Math.Cos(lat),
            Math.Cos(arc) - Math.Sin(lat) * Math.Sin(phi)) / Radians;
        return new(phi / Radians, Math.IEEERemainder(lon, 360),
            a.ElevationMeters + (b.ElevationMeters - a.ElevationMeters) * (meters / Distance(a, b)));
    }
}
