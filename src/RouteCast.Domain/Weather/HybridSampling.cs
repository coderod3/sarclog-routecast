using RouteCast.Domain.Routing;

namespace RouteCast.Domain.Weather;

public static class HybridSampling
{
    public static HashSet<int> Refine(RouteSection[] sections, SegmentedRoute path)
    {
        var indices = new HashSet<int>();
        int first = 0;
        foreach (int stop in path.DisconnectedSections.Append(sections.Length))
        {
            var profile = RoadEvidence.Profile(new([.. sections[first..stop].SelectMany(s => s.Geometry)], 0, default, []));
            var hills = profile.Windows.Where(w => w.UphillCandidate || w.DownhillCandidate || w.AbsoluteCandidate)
                .Select(w => (Start: w.StartMeters, End: w.EndMeters)).ToList();
            if (profile.HasGaps && profile.Samples[^1].GeometryMeters >= 3000)
                foreach (var (a, b) in profile.Samples.Zip(profile.Samples.Skip(1)))
                    if (a.ElevationMeters == null || b.ElevationMeters == null ||
                        a.GeometryMeters == b.GeometryMeters && a.ElevationMeters != b.ElevationMeters)
                        hills.Add((a.GeometryMeters - 3000, b.GeometryMeters + 3000));
            int vertex = 0;
            for (int i = first; i < stop; i++)
            {
                var origin = profile.Samples[vertex].GeometryMeters;
                foreach (var (segment, index) in path.Segments.Index().Select(p => (p.Item, p.Index)))
                    if (segment.SectionIndex == i && hills.Any(h => h.End > origin + segment.Spans[0].StartMeters &&
                        h.Start < origin + segment.Spans[^1].EndMeters)) indices.Add(index);
                vertex += sections[i].Geometry.Length;
            }
            first = stop;
        }
        return indices;
    }
}
