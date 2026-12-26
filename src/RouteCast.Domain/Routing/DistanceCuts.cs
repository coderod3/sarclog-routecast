using System.Collections.Immutable;

namespace RouteCast.Domain.Routing;

internal record DistanceCuts(double End, double ProviderMeters, DistanceSource Source,
    bool Interpolated, ImmutableArray<SpanSlice> Slices)
{
    private const double Resolution = 1e-6;

    public static IEnumerable<DistanceCuts> Create(RouteSection section, double[] distances)
    {
        var spans = section.Spans;
        double unknown = spans.IsEmpty ? distances[^1] : distances[spans[0].Offset];
        bool valid = section.ProviderMeters > 0;
        double sum = 0;
        for (int i = 0; i < spans.Length; i++)
        {
            int stop = i + 1 < spans.Length ? spans[i + 1].Offset : distances.Length - 1;
            double extent = distances[stop] - distances[spans[i].Offset];
            if (spans[i].LengthMeters == null) unknown += extent;
            else valid &= spans[i].LengthMeters > 0 && extent > 0;
            sum += spans[i].LengthMeters ?? 0;
        }
        double residual = section.ProviderMeters - sum;
        var source = !valid ? DistanceSource.Conflict
            : unknown == 0 ? Math.Abs(residual) <= Resolution ? DistanceSource.Local : DistanceSource.Conflict
            : residual <= 0 ? DistanceSource.Conflict
            : sum > 0 ? DistanceSource.Partial : DistanceSource.SummaryShare;

        double start = 0, cursor = 0, road = 0;
        bool interpolated = false;
        var slices = ImmutableArray.CreateBuilder<SpanSlice>();
        for (int i = spans.IsEmpty || spans[0].Offset > 0 ? -1 : 0; i < spans.Length; i++)
        {
            var span = i < 0 ? new RoadSpan(0) : spans[i];
            int stop = i + 1 < spans.Length ? spans[i + 1].Offset : distances.Length - 1;
            double left = distances[span.Offset], right = distances[stop];
            if (right == left) continue;
            double ratio = source == DistanceSource.Conflict ? section.ProviderMeters / distances[^1]
                : span.LengthMeters is double local ? local / (right - left) : residual / unknown;
            while (cursor < right)
            {
                double available = RouteSegmenter.LimitMeters - road;
                double end = Math.Min(right, start + RouteSegmenter.LimitMeters);
                bool roadCut = (end - cursor) * ratio > available + Resolution;
                if (roadCut) end = cursor + available / ratio;
                if (end <= cursor) throw new ArgumentException("Insufficient distance resolution.");
                double share = roadCut ? available : Math.Min(available, (end - cursor) * ratio);
                slices.Add(new(span.Offset, stop, span.SegmentRef, span.Attributes,
                    left, right, cursor, end, share));
                road += share;
                cursor = end;
                if (roadCut || road >= RouteSegmenter.LimitMeters || cursor >= start + RouteSegmenter.LimitMeters
                    || cursor == distances[^1])
                {
                    yield return new(cursor, road, source, interpolated || cursor < right, slices.ToImmutable());
                    slices.Clear();
                    interpolated = cursor < right;
                    start = cursor;
                    road = 0;
                }
            }
        }
    }
}
