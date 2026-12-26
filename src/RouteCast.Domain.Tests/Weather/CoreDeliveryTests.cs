using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Xml.Linq;
using Microsoft.Extensions.Configuration;
using RouteCast.Api.Providers;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Weather;

public class CoreDeliveryTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UnixEpoch;
    private static readonly ForecastKey[] Keys = Enumerable.Range(0, 544)
        .Select(i => new ForecastKey(new(-15m, -55m + i * .025m, .05m), Now)).ToArray();

    [Theory]
    [InlineData(544, 28)]
    [InlineData(20, 1)]
    public async Task LongTripReordersLocationsAndReusesWindows(int maximum, int requests)
    {
        var clock = new TestClock(Now);
        var handler = new WeatherHandler((request, _) =>
        {
            var url = request.RequestUri!;
            Assert.EndsWith("/timelinemulti", url.AbsolutePath);
            var coords = Uri.UnescapeDataString(url.Query.Split("locations=")[1].Split('&')[0]).Split('|');
            Assert.InRange(coords.Length, 2, 20);
            var locations = coords.Reverse().Select(pair =>
            {
                var location = JsonNode.Parse(TimelineTests.Payload("UTC", Now))!;
                var longitude = decimal.Parse(pair.Split(',')[1], CultureInfo.InvariantCulture);
                location["latitude"] = -15;
                location["longitude"] = longitude;
                location["days"]![0]!["hours"]![0]!["temp"] = longitude;
                return location;
            }).ToArray();
            return Task.FromResult(new HttpResponseMessage
            { Content = JsonContent.Create(new { queryCost = locations.Length, locations }) });
        });
        using var client = new HttpClient(handler);
        using var cache = new ForecastCache(new TimelineProvider(client, "dummy", clock, 20), clock);
        var result = await cache.ReadAsync(Keys.Concat(Keys), maxCalls: maximum);
        foreach (var key in Keys.Take(maximum))
        {
            Assert.Equal(ForecastStatus.Fresh, result[key].Status);
            Assert.Equal(key.Point.Longitude, result[key].Hour!.TemperatureCelsius);
        }
        Assert.All(Keys.Skip(maximum), k => Assert.Equal(ForecastError.Budget, result[k].Error));
        await cache.ReadAsync(Keys.Take(maximum), maxCalls: 0);
        Assert.Equal(requests, handler.Calls);
        Assert.Equal((long)maximum, cache.QueryCost);
    }

    [Fact]
    public async Task BadLocationIsIsolated()
    {
        var row = JsonNode.Parse(TimelineTests.Payload("UTC", Now))!;
        row["latitude"] = -15;
        row["longitude"] = -55;
        using var client = new HttpClient(new WeatherHandler((_, _) => Task.FromResult(new HttpResponseMessage
        {
            Content = JsonContent.Create(new { locations = new object[] { new { latitude = -15, longitude = -54.975 }, row } })
        })));
        var clock = new TestClock(Now);
        using var cache = new ForecastCache(new TimelineProvider(client, "dummy", clock, 20), clock);
        var result = await cache.ReadAsync(Keys.Take(2));
        Assert.Equal(ForecastStatus.Fresh, result[Keys[0]].Status);
        Assert.Equal(ForecastError.InvalidPayload, result[Keys[1]].Error);
    }

    [Theory]
    [InlineData("Perigo Potencial", OfficialWeatherWarning.Yellow)]
    [InlineData("Perigo", OfficialWeatherWarning.Orange)]
    [InlineData("Grande Perigo", OfficialWeatherWarning.Red)]
    public void CapTracksSpaceTimeAndCancellation(string label, OfficialWeatherWarning expected)
    {
        var cap = XElement.Parse($"""
            <alert xmlns="urn:oasis:names:tc:emergency:cap:1.2">
              <identifier>1</identifier><sender>test</sender><sent>1970-01-01T00:00:00Z</sent>
              <status>Actual</status><scope>Public</scope><msgType>Alert</msgType>
              <info><headline>Severidade Grau: {label}</headline>
                <expires>1970-01-01T01:00:00Z</expires>
                <area><polygon>-1,1 1,1 1,2 -1,2 -1,1</polygon></area>
              </info>
            </alert>
            """);
        var data = Inmet.Parse([cap], Now);
        Assert.True(data.Complete);
        var hour = TimeSpan.FromHours(1);
        var grid = new RouteSampling([new DrivingSegment(0, [new(0, 0), new(0, 3)], 333000,
            hour, TimingSource.Summary, [], 333000, DistanceSource.Local, false)], dense: false);
        var sample = new WeatherSample(0, default, Now, Now, hour, new(0, 0));
        Assert.Equal(expected, data.Match(sample, TimeSpan.Zero, grid)?.Color);
        Assert.Null(data.Match(sample with { StartUtc = Now.AddMinutes(50) }, TimeSpan.Zero, grid));
        Assert.Null(data.Match(sample with { StartUtc = Now.AddHours(1) }, TimeSpan.Zero, grid));
        Assert.True(InmetSnapshot.Intersects([new(1, 0), new(1, 3)], data.Notices[0].Areas[0]));
        Assert.False(InmetSnapshot.Intersects([new(2, 0), new(2, 3)], data.Notices[0].Areas[0]));
        var cancel = new XElement(cap);
        var ns = cap.Name.Namespace;
        cancel.SetElementValue(ns + "identifier", "2");
        cancel.SetElementValue(ns + "msgType", "Cancel");
        cancel.SetElementValue(ns + "references", "test,1,1970-01-01T00:00:00Z");
        Assert.Empty(Inmet.Parse([cancel, cap], Now).Notices);
        Assert.False(Inmet.Parse([new XElement("invalid")], Now).Complete);
    }

    [Theory]
    [InlineData("Chuva.", "Chuva. Confira.")]
    [InlineData("IR 0", null)]
    public async Task GeminiIsRestrictedToEngineFacts(string fact, string? expected)
    {
        using var client = new HttpClient(new WeatherHandler(async (request, ct) =>
        {
            Assert.Equal("generativelanguage.googleapis.com", request.RequestUri!.Host);
            Assert.True(request.Headers.Contains("x-goog-api-key"));
            Assert.DoesNotContain("private-key", await request.Content!.ReadAsStringAsync(ct));
            var text = JsonSerializer.Serialize(new { fact, tip = "Confira." });
            var content = new { parts = new[] { new { text } } };
            return new HttpResponseMessage
            {
                Content = JsonContent.Create(new
                { candidates = new[] { new { finishReason = "STOP", content } } })
            };
        }));
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        { ["Gemini:ApiKey"] = "private-key" }).Build();
        var service = new TravelSummary(client, config);
        Assert.Equal(expected, await service.Generate(["Chuva."], ["Confira."], default));
    }
}
