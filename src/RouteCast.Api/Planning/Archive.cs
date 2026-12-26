using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using NpgsqlTypes;
using RouteCast.Api.Accounts;
using RouteCast.Api.Analysis;
using RouteCast.Api.Data;
using RouteCast.Api.Weather;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Planning;

public sealed record RouteTotals(int Route, string[] Notices, double Meters, TimeSpan Driving, bool ContinuousWarning, TimeSpan[] BestShifts);
public sealed record ArchivedReport(Diagnostics Diagnostics, string Advisory, ForecastProgress? Progress, RouteTotals[] Routes);
internal sealed record ArchivedRoad(RoadClassification Road, RiskLevel? MeteorologicalPeak, DistanceSource Distance,
    TimingSource Timing, TimeSpan Alerts, bool Approximate)
{
    public string[] Missing { get; init; } = [];
    public int PeakIndex { get; init; } = -1;
    public string? Explanation { get; init; }
}
internal sealed record ArchivedWeather(ForecastResult Forecast, SegmentRiskResult? Factors);

public sealed class AnalysisArchive(RouteCastDbContext db, Tenant tenant)
{
    private readonly List<ForecastEvidence> evidence = [];

    internal static string Json<T>(T value) => JsonSerializer.Serialize(value);
    private static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));

    private T Add<T>(T item) where T : TenantRecord
    {
        item.CompanyId = tenant.Id;
        db.Set<T>().Add(item);
        return item;
    }

    public (RiskAnalysis Analysis, List<OptionRecord> Options) Write(Guid plan, long version, DateTimeOffset now,
        string snapshot, AnalysisReport report)
    {
        var analysis = Add(new RiskAnalysis
        {
            PlanId = plan,
            Version = version,
            Created = now,
            Snapshot = snapshot,
            Policy = report.Diagnostics.Policy,
            Report = Json(new ArchivedReport(report.Diagnostics, report.Advisory, report.Progress, report.Routes.Select(r =>
                new RouteTotals(r.Route, r.Notices, r.Meters, r.Driving, r.ContinuousWarning,
                    r.BestTimes.Select(b => b.Shift).ToArray())).ToArray()))
        });
        return (analysis, report.Routes.SelectMany(r => Write(analysis, r, report)).ToList());
    }

    public async Task SaveAsync(CancellationToken ct)
    {
        await db.SaveChangesAsync(ct);
        if (evidence.Count == 0) return;
        var connection = (NpgsqlConnection)db.Database.GetDbConnection();
        await using var copy = await connection.BeginBinaryImportAsync("""
            COPY "ForecastEvidence" ("CompanyId", "Id", "AssessmentId", "ForecastId", "AlternateId", "Start", "Sample", "Observation")
            FROM STDIN (FORMAT BINARY)
            """, ct);
        foreach (var e in evidence)
        {
            await copy.StartRowAsync(ct);
            await copy.WriteAsync(e.CompanyId, NpgsqlDbType.Uuid, ct);
            await copy.WriteAsync(e.Id, NpgsqlDbType.Uuid, ct);
            await copy.WriteAsync(e.AssessmentId, NpgsqlDbType.Uuid, ct);
            foreach (var reference in new[] { e.ForecastId, e.AlternateId })
                if (reference is { } id) await copy.WriteAsync(id, NpgsqlDbType.Uuid, ct);
                else await copy.WriteNullAsync(ct);
            await copy.WriteAsync(e.Start, NpgsqlDbType.TimestampTz, ct);
            await copy.WriteAsync(e.Sample, NpgsqlDbType.Text, ct);
            await copy.WriteAsync(e.Observation, NpgsqlDbType.Text, ct);
        }
        await copy.CompleteAsync(ct);
        evidence.Clear();
    }

    private List<OptionRecord> Write(RiskAnalysis analysis, RouteReport route, AnalysisReport report)
    {
        var geometry = Json(route.Source!);
        var alternative = Add(new RouteAlternative
        {
            AnalysisId = analysis.Id,
            Ordinal = route.Route,
            Geometry = geometry,
            Digest = Digest(geometry),
            Blocked = route.Blocked,
            BeyondSevenDays = route.BeyondSevenDays
        });
        if (route.Candidates.Length == 0) return [];
        var segments = RouteSegmenter.Split(route.Source!.Sections).Segments.Select((segment, i) =>
            Add(new RouteSegment
            {
                AlternativeId = alternative.Id,
                Ordinal = i,
                Driving = segment.Duration,
                Meters = segment.ProviderMeters,
                Points = Json(segment.Geometry)
            })).ToArray();
        return route.Candidates.Select((c, index) =>
        {
            var metrics = OptionSummary.Describe(report, route, c, index);
            var option = Add(new OptionRecord
            {
                AlternativeId = alternative.Id,
                Shift = c.Shift,
                Departure = c.Departure.ToUniversalTime(),
                Arrival = c.Arrival.ToUniversalTime(),
                Comparable = c.ApprovalEvidence,
                Recommended = metrics.Recommended,
                Feasible = c.Feasible,
                RiskIndex = c.Risk.Index,
                Level = c.Risk.Maximum,
                BeyondHorizon = c.BeyondHorizon,
                OfficialCoverage = c.Confirmed,
                Metrics = Json(metrics)
            });
            foreach (var stop in c.Stops)
                Add(new PlannedStop
                {
                    OptionId = option.Id,
                    Activity = stop.Activity.ToString(),
                    Start = stop.Start.ToUniversalTime(),
                    End = stop.End.ToUniversalTime(),
                    Segment = stop.SegmentIndex
                });
            for (int i = 0; i < c.Segments.Length; i++) Write(option, segments[i], c.Segments[i]);
            return option;
        }).ToList();
    }

    private void Write(OptionRecord option, RouteSegment segment, SegmentReport s)
    {
        var assessment = Add(new SegmentAssessment
        {
            OptionId = option.Id,
            SegmentId = segment.Id,
            Level = s.ObservedLevel,
            Covered = s.FreshEssential,
            Road = Json(new ArchivedRoad(s.Road, s.MeteorologicalPeak, s.Distance, s.Timing, s.Alerts, s.Approximate)
            { Missing = s.Missing, PeakIndex = s.PeakIndex, Explanation = OptionSummary.Explain(s) })
        });
        for (int j = 0; j < s.Samples.Length; j++)
        {
            var forecast = s.Forecasts[j];
            bool stored = forecast.Hour?.RecordId != null || forecast.Hour?.AlternateId != null;
            evidence.Add(new ForecastEvidence
            {
                CompanyId = tenant.Id,
                AssessmentId = assessment.Id,
                Start = s.Samples[j].StartUtc.ToUniversalTime(),
                ForecastId = forecast.Hour?.RecordId,
                AlternateId = forecast.Hour?.AlternateId,
                Sample = Json(s.Samples[j]),
                Observation = Json(new ArchivedWeather(stored ? forecast with { Hour = null } : forecast, s.Factors[j]))
            });
        }
    }

    internal async Task<ILookup<Guid, (WeatherRow Row, ArchivedWeather Weather)>> ReadAsync(Guid[] assessments, CancellationToken ct)
    {
        var rows = await db.Set<ForecastEvidence>().AsNoTracking()
            .Where(x => x.CompanyId == tenant.Id && assessments.Contains(x.AssessmentId)).OrderBy(x => x.Start).ToListAsync(ct);
        var ids = rows.SelectMany(r => new[] { r.ForecastId, r.AlternateId }).OfType<Guid>().Distinct().ToArray();
        var answers = (await db.Set<ForecastRecord>().AsNoTracking().Where(f => ids.Contains(f.Id)).ToListAsync(ct))
            .ToDictionary(f => f.Id, f => f.ToWindow().Hours);
        return rows.Select(r =>
        {
            var sample = JsonSerializer.Deserialize<WeatherRow>(r.Sample)!;
            var weather = JsonSerializer.Deserialize<ArchivedWeather>(r.Observation)!;
            ForecastHour? Hour(Guid? id) => id is { } key ? answers[key].GetValueOrDefault(sample.HourUtc) : null;
            var hour = Hour(r.AlternateId) is { } other ? ForecastHour.Merge(Hour(r.ForecastId), other) : Hour(r.ForecastId);
            return (r.AssessmentId, sample, hour == null ? weather : weather with { Forecast = weather.Forecast with { Hour = hour } });
        }).ToLookup(x => x.AssessmentId, x => (x.sample, x.Item3));
    }
}

public sealed record WeatherRow(int SegmentIndex, RouteCast.Domain.Weather.WeatherCell Cell, DateTimeOffset HourUtc,
    DateTimeOffset StartUtc, TimeSpan DrivingDuration, Position Midpoint);
