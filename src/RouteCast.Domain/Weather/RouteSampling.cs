using RouteCast.Domain.Routing;

namespace RouteCast.Domain.Weather;

public readonly record struct WeatherCell(decimal Latitude, decimal Longitude, decimal SizeDegrees)
{
    public static WeatherCell At(Position point, decimal size = 0.05m)
    {
        point.Validate();
        if (size < 0.001m || 180m % size != 0) throw new ArgumentOutOfRangeException(nameof(size));
        decimal Center(decimal x) => (decimal.Floor(x / size) + 0.5m) * size;
        var lat = Math.Min(90 - size / 2, Center((decimal)point.Latitude));
        var lon = Center(point.Longitude == 180 ? -180 : (decimal)point.Longitude);
        return new(lat, lon, size);
    }
}

public sealed record WeatherSample(int SegmentIndex, WeatherCell Cell, DateTimeOffset HourUtc,
    DateTimeOffset StartUtc, TimeSpan DrivingDuration, Position Midpoint);

public sealed record WeatherCoverage(TimeSpan Total, TimeSpan Available, TimeSpan Complete,
    bool BeyondHorizon)
{
    public static WeatherCoverage Measure(IEnumerable<WeatherSample> samples,
        Func<WeatherSample, (bool Available, bool Complete, bool Beyond)> lookup)
    {
        TimeSpan total = default, available = default, complete = default;
        bool beyond = false;
        foreach (var sample in samples)
        {
            var state = lookup(sample);
            total += sample.DrivingDuration;
            beyond |= state.Beyond;
            if (!state.Available || state.Beyond) continue;
            available += sample.DrivingDuration;
            if (state.Complete) complete += sample.DrivingDuration;
        }
        return new(total, available, complete, beyond);
    }
}

public sealed class RouteSampling
{
    private sealed record Slice(long Start, long End, WeatherCell Cell, Position? Representative = null);
    private sealed record Path(Position[] Points, double[] Meters, long Ticks, List<Slice> Slices)
    {
        public double West { get; } = Points.Min(p => p.Longitude);
        public double East { get; } = Points.Max(p => p.Longitude);
        public double South { get; } = Points.Min(p => p.Latitude);
        public double North { get; } = Points.Max(p => p.Latitude);

        public Position At(double ticks)
        {
            double x = ticks / Ticks * Meters[^1];
            int i = Array.BinarySearch(Meters, x);
            if (i >= 0) return Points[i];
            i = ~i;
            return RouteSegmenter.Interpolate(Points[i - 1], Points[i], x - Meters[i - 1]);
        }
    }

    private readonly Path[] paths;
    public RouteSampling(IEnumerable<DrivingSegment> segments, decimal sizeDegrees = 0.05m, bool dense = true, bool triple = false,
        IReadOnlySet<int>? refined = null)
    {
        paths = segments.Select((s, i) => Prepare(s, sizeDegrees, dense || refined?.Contains(i) == true, triple)).ToArray();
    }

    public bool Overlaps(int segment, double west, double east, double south, double north)
    {
        var p = paths[segment];
        return p.East >= west && p.West <= east && p.North >= south && p.South <= north;
    }

    public Position[] Clip(int segment, TimeSpan start, TimeSpan end)
    {
        var path = paths[segment];
        if (start < TimeSpan.Zero || start >= end || end.Ticks > path.Ticks) throw new ArgumentOutOfRangeException();
        var first = (double)start.Ticks / path.Ticks * path.Meters[^1];
        var last = (double)end.Ticks / path.Ticks * path.Meters[^1];
        var points = new List<Position> { path.At(start.Ticks) };
        var i = Array.BinarySearch(path.Meters, first);
        for (i = i < 0 ? ~i : i + 1; i < path.Meters.Length && path.Meters[i] < last; i++)
            points.Add(path.Points[i]);
        points.Add(path.At(end.Ticks));
        return [.. points];
    }

    public Position Midpoint(int segment) => paths[segment].At(paths[segment].Ticks / 2d);

    public IEnumerable<WeatherSample> Samples(DepartureCandidate candidate)
    {
        if (!candidate.Feasible) yield break;
        foreach (var drive in candidate.Events.Where(e => e.Activity == JourneyActivity.Driving))
        {
            var path = paths[drive.SegmentIndex];
            long first = drive.DrivingOffset.Ticks;
            long last = checked(first + (drive.End - drive.Start).Ticks);
            if (first < 0 || last > path.Ticks || last <= first) throw new ArgumentException("Invalid drive.");
            foreach (var slice in path.Slices)
            {
                if (slice.Start >= last) break;
                long cursor = Math.Max(first, slice.Start);
                long end = Math.Min(last, slice.End);
                while (cursor < end)
                {
                    var start = drive.Start.ToUniversalTime().AddTicks(cursor - first);
                    long within = start.Ticks % TimeSpan.TicksPerHour;
                    long count = Math.Min(end - cursor, TimeSpan.TicksPerHour - within);
                    yield return new(drive.SegmentIndex, slice.Cell, start.AddTicks(-within), start,
                        TimeSpan.FromTicks(count), slice.Representative ?? path.At(cursor + count / 2d));
                    cursor += count;
                }
            }
        }
    }

    private static Path Prepare(DrivingSegment segment, decimal size, bool dense, bool triple)
    {
        var points = segment.Geometry.ToArray();
        var meters = new double[points.Length];
        for (int i = 0; i < points.Length; i++)
        {
            points[i].Validate();
            if (i > 0) meters[i] = meters[i - 1] + RouteSegmenter.Distance(points[i - 1], points[i]);
        }
        if (points.Length < 2 || meters[^1] <= 0 || segment.Duration <= TimeSpan.Zero)
            throw new ArgumentException("Invalid segment.");
        _ = WeatherCell.At(points[0], size);
        var path = new Path(points, meters, segment.Duration.Ticks, []);
        if (!dense)
        {
            double[] pointsAt = triple ? [.05, .50, .95] : [.50];
            long start = 0;
            for (int i = 0; i < pointsAt.Length; i++)
            {
                long end = i == pointsAt.Length - 1 ? path.Ticks :
                    (long)(path.Ticks * (pointsAt[i] + pointsAt[i + 1]) / 2);
                var representative = path.At(path.Ticks * pointsAt[i]);
                if (end > start) path.Slices.Add(new(start, end, WeatherCell.At(representative, size), representative));
                start = end;
            }
            return path;
        }
        long previous = 0;
        for (int i = 1; i < points.Length; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            var fractions = new SortedSet<double> { 1 };
            Crossings(a.Latitude, b.Latitude - a.Latitude);
            Crossings(a.Longitude, Math.IEEERemainder(b.Longitude - a.Longitude, 360));
            foreach (var f in fractions)
            {
                double x = meters[i - 1] + f * (meters[i] - meters[i - 1]);
                long end = (long)Math.Round(x / meters[^1] * path.Ticks);
                if (end <= previous) continue;
                var cell = WeatherCell.At(path.At((previous + end) / 2d), size);
                if (path.Slices.Count > 0 && path.Slices[^1].Cell == cell)
                    path.Slices[^1] = path.Slices[^1] with { End = end };
                else path.Slices.Add(new(previous, end, cell));
                previous = end;
            }

            void Crossings(double origin, double delta)
            {
                double step = (double)size;
                double low = Math.Min(origin, origin + delta), high = Math.Max(origin, origin + delta);
                for (double j = Math.Floor(low / step) + 1; j * step < high; j++)
                {
                    double fraction = (j * step - origin) / delta;
                    if (fraction > 0 && fraction < 1) fractions.Add(fraction);
                }
            }
        }
        return path;
    }
}
