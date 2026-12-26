using System.Collections.Immutable;

namespace RouteCast.Domain.Routing;

public readonly record struct Position(double Latitude, double Longitude, double? ElevationMeters = null)
{
    internal void Validate()
    {
        if (!(Latitude is >= -90 and <= 90 && Longitude is >= -180 and <= 180)
            || ElevationMeters is double z && !double.IsFinite(z))
            throw new ArgumentOutOfRangeException(nameof(Position));
    }
}

public sealed record RoadSpan(int Offset, TimeSpan? Duration = null, string? SegmentRef = null,
    ImmutableArray<string>? Attributes = null, double? LengthMeters = null);

public sealed record RouteSection(ImmutableArray<Position> Geometry, double ProviderMeters,
    TimeSpan Duration, ImmutableArray<RoadSpan> Spans);

public enum DistanceSource { Local, Partial, SummaryShare, Conflict }
public enum TimingSource { Summary, Local, Estimated, Conflict }

public sealed record SpanSlice(int Offset, int EndOffset, string? SegmentRef,
    ImmutableArray<string>? Attributes, double OriginalStartMeters, double OriginalEndMeters,
    double StartMeters, double EndMeters, double ProviderMeters)
{
    public double GeometryMeters => EndMeters - StartMeters;
}

public sealed record DrivingSegment(int SectionIndex, ImmutableArray<Position> Geometry,
    double GeometryMeters, TimeSpan Duration, TimingSource Timing, ImmutableArray<SpanSlice> Spans,
    double ProviderMeters, DistanceSource DistanceSource, bool InterpolatedDistance)
{
    public bool EstimatedDuration => Timing is TimingSource.Estimated or TimingSource.Conflict;
    public bool ConfirmedRoadLimit => DistanceSource == DistanceSource.Local && !InterpolatedDistance
        && ProviderMeters <= RouteSegmenter.LimitMeters;
}

public sealed record SegmentedRoute(ImmutableArray<DrivingSegment> Segments, double ProviderMeters,
    double GeometryMeters, ImmutableArray<int> InconsistentTimingSections)
{
    public ImmutableArray<int> DisconnectedSections { get; init; } = [];
    public double DistanceDifferenceMeters => GeometryMeters - ProviderMeters;
}
