using System.Collections.Immutable;
using RouteCast.Domain.Routing;

namespace RouteCast.Domain.Risk;

public sealed record PavementPiece(double Start, double End, bool? Paved, bool Conflict, string Source);

public sealed record RoadClassification(RoadType? Type, string Reason, Dictionary<RoadType, double> Meters,
    double UnknownMeters, bool NetSlope, bool AbsoluteSlope)
{
    public RoadType[] PossibleTypes { get; init; } = [];
    public bool DirtRoadSignal { get; init; }
    public bool FullCoverage => UnknownMeters == 0 && Type.HasValue;
    public bool ProvisionalMountain => NetSlope;

    public static RoadClassification[] ForRoute(RouteSection[] sections, SegmentedRoute route,
        IReadOnlyDictionary<string, bool> pavement, IReadOnlyDictionary<string, PavementPiece[]> intervals)
    {
        var results = new List<RoadClassification>();
        int first = 0;
        foreach (int stop in route.DisconnectedSections.Append(sections.Length))
        {
            var points = sections[first..stop].SelectMany(s => s.Geometry).ToImmutableArray();
            // Regra provisória: a serra é medida no percurso contínuo, antes do corte em trechos de 50 km.
            var profile = RoadEvidence.Profile(new(points, 0, TimeSpan.Zero, []));
            int vertex = 0;
            for (int i = first; i < stop; i++)
            {
                double origin = profile.Samples[vertex].GeometryMeters;
                foreach (var segment in route.Segments.Where(s => s.SectionIndex == i))
                    results.Add(Classify(segment, pavement, intervals, profile, origin));
                vertex += sections[i].Geometry.Length;
            }
            first = stop;
        }
        return results.ToArray();
    }

    public static RoadClassification Resolve(DrivingSegment segment, IReadOnlyDictionary<string, bool> pavement) =>
        Classify(segment, pavement, new Dictionary<string, PavementPiece[]>(),
            RoadEvidence.Profile(new(segment.Geometry, segment.ProviderMeters, segment.Duration, [])),
            -segment.Spans[0].StartMeters);

    private static RoadClassification Classify(DrivingSegment segment, IReadOnlyDictionary<string, bool> pavement,
        IReadOnlyDictionary<string, PavementPiece[]> intervals, ElevationProfile profile, double origin)
    {
        double from = origin + segment.Spans[0].StartMeters, to = origin + segment.Spans[^1].EndMeters;
        var mountains = new List<(double Start, double End)>();
        bool absolute = false;
        foreach (var w in profile.Windows.Where(w => w.EndMeters > from && w.StartMeters < to).OrderBy(w => w.StartMeters))
        {
            absolute |= w.AbsoluteCandidate;
            if (!w.UphillCandidate && !w.DownhillCandidate) continue;
            if (mountains.Count > 0 && w.StartMeters <= mountains[^1].End)
                mountains[^1] = (mountains[^1].Start, Math.Max(mountains[^1].End, w.EndMeters));
            else mountains.Add((w.StartMeters, w.EndMeters));
        }
        var totals = new Dictionary<RoadType, double>();
        double unknown = 0;
        var potential = new Dictionary<RoadType, double>();
        void Possible(RoadType type, double meters)
        {
            if (meters > 0) potential[type] = potential.GetValueOrDefault(type) + meters;
        }
        bool conflict = false, dirt = false;
        void Add(RoadType type, double meters)
        {
            if (meters > 0) totals[type] = totals.GetValueOrDefault(type) + meters;
        }
        foreach (var span in segment.Spans)
        {
            bool dirtSignal = span.Attributes?.Contains("dirtRoad") == true;
            dirt |= dirtSignal;
            PavementPiece[] pieces;
            if (span.SegmentRef is string id && intervals.TryGetValue(id, out var partition))
                pieces = partition;
            else if (span.SegmentRef is string reference && pavement.TryGetValue(reference, out var state))
                pieces = [new(0, 1, state, false, "Uniform")];
            else pieces = [new(0, 1, null, false, "Gap")];
            double cursor = 0;
            foreach (var piece in pieces)
            {
                if (piece.Start != cursor || !(piece.End > cursor && piece.End <= 1))
                    throw new ArgumentException("Invalid pavement partition.");
                cursor = piece.End;
            }
            if (cursor != 1) throw new ArgumentException("Incomplete pavement partition.");
            double length = span.OriginalEndMeters - span.OriginalStartMeters;
            double ratio = span.ProviderMeters / span.GeometryMeters;
            foreach (var piece in pieces)
            {
                double start = Math.Max(span.StartMeters, span.OriginalStartMeters + length * piece.Start);
                double end = Math.Min(span.EndMeters, span.OriginalStartMeters + length * piece.End);
                if (end <= start) continue;
                var meters = (end - start) * ratio;
                conflict |= piece.Conflict;

                double hill = Math.Min(meters, mountains.Sum(m => Math.Max(0,
                    Math.Min(m.End, end + origin) - Math.Max(m.Start, start + origin))) * ratio);
                bool divided = span.Attributes?.Contains("dividedRoad") == true;
                if (piece.Paved == null && !dirtSignal)
                {
                    unknown += meters;
                    Possible(RoadType.Unpaved, meters);
                    Possible(RoadType.Mountain, hill);
                    if (divided || span.Attributes == null) Possible(RoadType.Divided, meters - hill);
                    if (!divided) Possible(RoadType.SingleCarriageway, meters - hill);
                    continue;
                }
                bool paved = piece.Paved == true;
                conflict |= !paved && (divided || hill > 0) || paved && dirtSignal;
                if (!paved) Add(RoadType.Unpaved, meters);
                else
                {
                    Add(RoadType.Mountain, hill);
                    if (span.Attributes == null)
                    {
                        unknown += meters - hill;
                        Possible(RoadType.Divided, meters - hill);
                        Possible(RoadType.SingleCarriageway, meters - hill);
                    }
                    else Add(divided ? RoadType.Divided : RoadType.SingleCarriageway, meters - hill);
                }
            }
        }
        if (Math.Abs(totals.Values.Sum() + unknown - segment.ProviderMeters) > Math.Max(.001, segment.ProviderMeters * 1e-8))
            throw new ArgumentException("Invalid road coverage.");
        bool gap = profile.HasGaps && profile.Samples[^1].GeometryMeters >= 3000 &&
            profile.Samples.Zip(profile.Samples.Skip(1)).Any(pair =>
                pair.First.GeometryMeters < to + 3000 && pair.Second.GeometryMeters > from - 3000 &&
                (pair.First.ElevationMeters == null || pair.Second.ElevationMeters == null ||
                 pair.First.GeometryMeters == pair.Second.GeometryMeters &&
                 pair.First.ElevationMeters != pair.Second.ElevationMeters));
        var ranked = totals.OrderByDescending(pair => pair.Value).ToArray();
        double next = ranked.Length > 1 ? ranked[1].Value : 0;
        string? reason = conflict ? "OverlappingEvidence"
            : segment.DistanceSource == DistanceSource.Conflict ? "ConflictingDistance"
            : gap ? "ElevationGap"
            : ranked.Length == 0 ? "MissingRoadData"
            : ranked[0].Value <= next + unknown + 0.000001 ? unknown > 0 ? "InsufficientCoverage" : "Tie" : null;
        double leading = ranked.FirstOrDefault().Value;
        RoadType[] plausible = reason == null ? [ranked[0].Key]
            : conflict || gap || segment.DistanceSource == DistanceSource.Conflict ? []
            : Enum.GetValues<RoadType>().Where(type =>
                totals.GetValueOrDefault(type) + potential.GetValueOrDefault(type) > 0 &&
                totals.GetValueOrDefault(type) + potential.GetValueOrDefault(type) + .000001 >= leading).ToArray();
        return new(reason == null ? ranked[0].Key : null, reason ?? (unknown > 0 ? "PartialPredominance" : "Predominant"),
            totals, unknown, mountains.Count > 0, absolute)
        { DirtRoadSignal = dirt, PossibleTypes = plausible };
    }
}
