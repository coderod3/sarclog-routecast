using System.Collections.Immutable;

namespace RouteCast.Domain.Routing;

public sealed record AttributeCoverage(ImmutableDictionary<string, double> GeometryMeters,
    double UnknownMeters, double OverlappingMeters, double EmptyFlagsMeters);

public sealed record GradeWindow(double StartMeters, double EndMeters, double SignedPercent,
    double AbsolutePercent)
{
    public bool UphillCandidate => SignedPercent > 5;
    public bool DownhillCandidate => SignedPercent < -5;
    public bool AbsoluteCandidate => AbsolutePercent > 5;
}

public sealed record ElevationSample(double GeometryMeters, double? ElevationMeters);
public sealed record ElevationProfile(ImmutableArray<ElevationSample> Samples,
    ImmutableArray<GradeWindow> Windows, bool HasGaps);

public static class RoadEvidence
{
    public static AttributeCoverage Coverage(DrivingSegment segment)
    {
        var totals = ImmutableDictionary.CreateBuilder<string, double>();
        double unknown = 0, overlap = 0, empty = 0;
        foreach (var slice in segment.Spans)
        {
            if (slice.Attributes is not { IsDefault: false } flags)
            {
                unknown += slice.GeometryMeters;
                continue;
            }
            if (flags.IsEmpty) empty += slice.GeometryMeters;
            if (flags.Any(string.IsNullOrWhiteSpace)) unknown += slice.GeometryMeters;
            int count = 0;
            foreach (string flag in flags.Distinct())
            {
                if (string.IsNullOrWhiteSpace(flag))
                    continue;
                totals[flag] = totals.GetValueOrDefault(flag) + slice.GeometryMeters;
                count++;
            }
            if (count > 1) overlap += slice.GeometryMeters;
        }
        return new(totals.ToImmutable(), unknown, overlap, empty);
    }

    public static ElevationProfile Profile(RouteSection section)
    {
        const double width = 3000;
        var samples = ImmutableArray.CreateBuilder<ElevationSample>();
        var windows = ImmutableArray.CreateBuilder<GradeWindow>();
        var run = new List<(double X, double Z, double Variation)>();
        double distance = 0;
        bool gaps = false;
        Position? previous = null;
        foreach (var point in section.Geometry)
        {
            point.Validate();
            if (previous is Position last) distance += RouteSegmenter.Distance(last, point);
            previous = point;
            double x = Math.Round(distance, 6);
            samples.Add(new(x, point.ElevationMeters));
            if (point.ElevationMeters == null || run.Count > 0 && run[^1].X == x && run[^1].Z != point.ElevationMeters)
            {
                gaps = true;
                Flush();
            }
            if (point.ElevationMeters is double z && (run.Count == 0 || run[^1].X != x))
                run.Add((x, z, run.Count == 0 ? 0 : run[^1].Variation + Math.Abs(z - run[^1].Z)));
        }
        Flush();
        return new(samples.ToImmutable(), windows.ToImmutable(), gaps);

        void Flush()
        {
            int left = 0, right = 0;
            foreach (var start in run.SelectMany(p => new[] { p.X, Math.Round(p.X - width, 6) })
                         .Distinct().Order())
            {
                double end = Math.Round(start + width, 6);
                if (start < run[0].X || end > run[^1].X) continue;
                var a = At(start, ref left);
                var b = At(end, ref right);
                windows.Add(new(start, end, (b.Z - a.Z) / 30, (b.Variation - a.Variation) / 30));
            }
            int next = 0, up = 0, down = 0, absolute = 0;
            foreach (var end in run)
            {
                while (next < run.Count && Math.Round(end.X - run[next].X, 6) >= width)
                {
                    if (Score(next, 1) < Score(up, 1)) up = next;
                    if (Score(next, -1) < Score(down, -1)) down = next;
                    if (Score(next, 0) < Score(absolute, 0)) absolute = next;
                    next++;
                }
                if (next == 0) continue;
                foreach (int i in new[] { up, down, absolute }.Distinct())
                {
                    var start = run[i];
                    double length = Math.Round(end.X - start.X, 6);
                    if (length <= width) continue;
                    var candidate = new GradeWindow(start.X, end.X, (end.Z - start.Z) * 100 / length,
                        (end.Variation - start.Variation) * 100 / length);
                    if (candidate.AbsoluteCandidate) windows.Add(candidate);
                }
            }
            run.Clear();

            double Score(int i, int direction) =>
                (direction == 0 ? run[i].Variation : direction * run[i].Z) - 0.05 * run[i].X;
        }

        (double Z, double Variation) At(double x, ref int i)
        {
            while (run[i].X < x) i++;
            var b = run[i];
            if (b.X == x) return (b.Z, b.Variation);
            var a = run[i - 1];
            var t = (x - a.X) / (b.X - a.X);
            return (a.Z + t * (b.Z - a.Z), a.Variation + t * (b.Variation - a.Variation));
        }
    }
}
