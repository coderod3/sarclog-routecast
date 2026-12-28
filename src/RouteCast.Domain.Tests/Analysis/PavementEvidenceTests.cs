using RouteCast.Api.Pavement;
using RouteCast.Api.Analysis;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Tests.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Analysis;

public class PavementEvidenceTests
{
    private static readonly TimeSpan First = TimeSpan.FromMinutes(175);

    [Fact]
    public async Task OfficialRefWithNamespaceAndDirection()
    {
        const string directed = "here:cm:segment:87628529#+0..0.35066";
        using var http = new HttpClient(new WeatherHandler((request, _) =>
        {
            Assert.Equal("https://smap.hereapi.com/v8/maps/attributes/segments", request.RequestUri!.GetLeftPart(UriPartial.Path));
            var args = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal(directed, args["segmentRefs"].ToString());
            Assert.Equal("LINK_ATTRIBUTE_FCn(PAVED)", args["attributes"].ToString());
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent("""
                {"refReplacements":{"0":":1742895365354:","1":"here:cm:segment"},
                 "segments":[{"segmentRef":"$0:23600842:$1:87628529#+0..0.35066","attributeDirection":"+",
                    "attributes":{"LINK_ATTRIBUTE_FCN":[{"PAVED":"Y"}]}}]}
                """) });
        }));
        var evidence = await new HereMapAttributes(http, "fixture").GetAsync([directed], default);
        Assert.True(evidence.Values[directed]);
        Assert.Equal(1, evidence.Calls);
    }

    [Fact]
    public async Task RestrictedResponseExposesOnlyTraceSuffix()
    {
        using var http = new HttpClient(new WeatherHandler((_, _) =>
        {
            var response = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
            response.Headers.Date = DateTimeOffset.UnixEpoch;
            response.Headers.Add("X-Correlation-ID", "a137e0c3-94b1-4031-b013-e17811223344");
            response.Headers.RetryAfter = new(TimeSpan.FromSeconds(2));
            return Task.FromResult(response);
        }));
        var result = await new HereMapAttributes(http, "fixture").GetAsync(["here:cm:segment:851632317#-0..1"], default);
        Assert.Equal("11223344", result.CorrelationSuffix);
        Assert.Equal(DateTimeOffset.UnixEpoch, result.FailureUtc);
        Assert.Equal(TimeSpan.FromSeconds(2), result.RetryAfter);
        Assert.Equal("HTTP 429", result.Status);
    }

    private sealed class Scenario(string[] attributes, bool? paved, double elevation, decimal rain, bool blocked)
        : IRouteSource, IHourlyProvider, IPavementProvider
    {
        public string Name => "Fixture";
        public Task<Itinerary[]> RoutesAsync(AnalysisInput input, CancellationToken ct) =>
            Task.FromResult(Describe([new([new([new(0, 0, 0), new(0, .036, elevation)], 4000, First,
                [new(0, First, "a", [.. attributes], 4000)])], blocked, [])]));
        private Itinerary[] Describe(Itinerary[] routes) => attributes.Length > 0 || paved != null ? routes : routes.WithoutRoadDetails();
        public Task<PavementResult> GetAsync(IReadOnlyList<RouteSection> sections, IReadOnlySet<string> wanted, CancellationToken ct) =>
            Task.FromResult(Fixtures.Surface(wanted, paved));
        public Task<ForecastWindow> FetchAsync(ForecastPoint point, CancellationToken ct)
        {
            var now = DateTimeOffset.UnixEpoch;
            var rows = Enumerable.Range(0, 24).Select(i => now.AddHours(i)).ToDictionary(at => at,
                at => new ForecastHour(at, now, Name, "UTC", rain, 1, 2, 5000, 20));
            return Task.FromResult(new ForecastWindow(rows, now.AddDays(1)));
        }
    }

    private static async Task<CandidateReport> Run(Scenario data)
    {
        var now = DateTimeOffset.UnixEpoch;
        using var cache = new ForecastCache(data, new TestClock(now));
        var engine = Fixtures.Analysis(data, data, cache, 24);
        var report = await engine.AnalyzeAsync(new(new(0, 0), new(0, .036), new(350, 240, 900, 14000, 9500),
            new(VehicleBodyType.Closed, false), new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
            now.AddHours(8), WindowHours: 0), now, default);
        return report.Routes.Single().Candidates.Single();
    }

    [Fact]
    public async Task PositiveEvidenceAndUnknownRoadStaySeparate()
    {
        var dirt = await Run(new(["dirtRoad"], null, 0, 0, false));
        Assert.Equal(RoadType.Unpaved, dirt.Segments.Single().Road.Type);
        Assert.True(dirt.Comparable);
        Assert.Equal(49, dirt.Risk.Index);
        var unknown = await Run(new([], null, 0, 0, false));
        Assert.Equal(0m, unknown.Risk.Index);
        Assert.True(unknown.Comparable);
        Assert.False(unknown.ApprovalEvidence);
        Assert.DoesNotContain(RoadType.Mountain, unknown.Segments.Single().Road.PossibleTypes);
        var extreme = await Run(new([], null, 0, 30, false));
        Assert.Equal(99m, extreme.Risk.Index);
        Assert.True(extreme.Comparable);
        var hill = await Run(new([], true, 250, 30, false));
        Assert.Equal(RoadType.Mountain, hill.Segments.Single().Road.Type);
        Assert.True(hill.Comparable);
        Assert.Equal(99, hill.Risk.Index);
        Assert.True(hill.ApprovalEvidence);
        var part = hill.Segments.Single();
        CandidateReport With(RoadClassification road) => hill with { Segments = [part with { Road = road }] };
        Assert.True(With(part.Road with { UnknownMeters = 80 }).ApprovalEvidence);
        Assert.False(With(part.Road with { Type = null }).ApprovalEvidence);
        var blocked = await Run(new([], true, 250, 30, true));
        Assert.False(blocked.Comparable);
        Assert.False(blocked.ApprovalEvidence);
        Assert.Equal(99, blocked.Risk.Index);
    }
}
