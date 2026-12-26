using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using RouteCast.Api.Weather;
using Xunit;

namespace RouteCast.Domain.Tests.Weather;

internal sealed class TestClock(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;
    public override DateTimeOffset GetUtcNow() => Now;
}

internal sealed class WeatherHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> send)
    : HttpMessageHandler
{
    public int Calls;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Interlocked.Increment(ref Calls);
        return send(request, ct);
    }
}

public class TimelineTests
{
    private static readonly ForecastPoint Point = new(-23.525m, -46.625m, .05m);
    private static readonly DateTimeOffset Now = new(2026, 11, 1, 1, 0, 0, TimeSpan.Zero);
    private readonly TestClock clock = new(Now);

    internal static string Payload(string zone, params DateTimeOffset[] times)
    {
        var tz = TimeZoneInfo.FindSystemTimeZoneById(zone);
        return JsonSerializer.Serialize(new
        {
            timezone = zone,
            days = times.GroupBy(t => TimeZoneInfo.ConvertTime(t, tz).ToString("yyyy-MM-dd")).Select(g => new
            {
                datetime = g.Key,
                hours = g.Select(t => new
                {
                    datetime = TimeZoneInfo.ConvertTime(t, tz).ToString("HH:mm:ss"),
                    datetimeEpoch = t.ToUnixTimeSeconds(),
                    source = "fcst",
                    temp = -3,
                    precip = 0,
                    windspeed = 15,
                    windgust = 18,
                    visibility = 1.25
                })
            })
        });
    }

    private async Task<ForecastWindow> Fetch(string json)
    {
        var handler = new WeatherHandler((request, _) =>
        {
            Assert.Contains("/timeline/-23.525,-46.625?", request.RequestUri!.AbsolutePath + "?");
            Assert.Contains("unitGroup=metric&include=hours", request.RequestUri.Query);
            Assert.DoesNotContain("timezone=", request.RequestUri.Query);
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) });
        });
        using var http = new HttpClient(handler);
        var result = await new TimelineProvider(http, "dummy", clock).FetchAsync(Point, default);
        Assert.Equal(1, handler.Calls);
        return result;
    }

    [Fact]
    public async Task LocalMidnightAndMetricFields()
    {
        var window = await Fetch(Payload("America/Sao_Paulo", Now, Now.AddHours(2)));
        Assert.Equal(2, window.Hours.Count);
        var hour = window.Hours[Now.AddHours(2)];
        Assert.Equal(Now, hour.RetrievedUtc);
        Assert.Equal(Now.AddHours(2), hour.ValidUtc);
        Assert.Equal("Visual Crossing", hour.Provider);
        Assert.Equal("America/Sao_Paulo", hour.TimeZone);
        Assert.Equal(1250, hour.VisibilityMeters);
        Assert.Equal(-3, hour.TemperatureCelsius);
        Assert.Equal(0, hour.PrecipitationMmPerHour);
        Assert.Equal(15, hour.WindKph);
        Assert.Equal(18, hour.GustKph);
        Assert.Null(hour.OfficialWarning);
        Assert.False(hour.IsComplete);
        Assert.Equal(new DateTimeOffset(2026, 11, 15, 3, 0, 0, TimeSpan.Zero), window.HorizonExclusiveUtc);
    }

    [Fact]
    public async Task RepeatedLocalHourUsesDistinctEpochs()
    {
        var first = Now.AddHours(4);
        var window = await Fetch(Payload("America/New_York", first, first.AddHours(1)));
        Assert.True(window.Hours.ContainsKey(first));
        Assert.True(window.Hours.ContainsKey(first.AddHours(1)));
    }

    [Theory]
    [InlineData("precip", "0", "null")]
    [InlineData("precip", "0", "-1")]
    [InlineData("temp", "-3", "-274")]
    [InlineData("windspeed", "15", "-1")]
    [InlineData("visibility", "1.25", "null")]
    [InlineData("source", "\"fcst\"", "\"obs\"")]
    public async Task NeverInventRequiredValues(string name, string value, string replacement)
    {
        var json = Payload("UTC", Now).Replace($"\"{name}\":{value}", $"\"{name}\":{replacement}");
        var window = await Fetch(json);
        Assert.Equal(ForecastError.None, window.Error);
        if (name == "source") Assert.Empty(window.Hours);
        else
        {
            var h = window.Hours[Now];
            Assert.Null(name switch
            {
                "precip" => h.PrecipitationMmPerHour,
                "temp" => h.TemperatureCelsius,
                "windspeed" => h.WindKph,
                _ => h.VisibilityMeters
            });
            Assert.Equal(18, h.GustKph);
        }
    }

    [Fact]
    public async Task BrokenTimestampDoesNotDiscardNeighbors()
    {
        var window = await Fetch(Payload("UTC", Now, Now.AddHours(1), Now.AddHours(2))
            .Replace("02:00:00", "03:00:00").Replace("\"precip\":0,", ""));
        Assert.Equal(2, window.Hours.Count);
        Assert.Null(window.Hours[Now].PrecipitationMmPerHour);
        Assert.Equal(15, window.Hours[Now.AddHours(2)].WindKph);
        Assert.False(window.Hours.ContainsKey(Now.AddHours(1)));
    }

    [Fact]
    public async Task MissingGustIsUnknown()
    {
        var window = await Fetch(Payload("UTC", Now).Replace("\"windgust\":18,", ""));
        Assert.Null(window.Hours[Now].GustKph);
    }

    [Fact]
    public async Task RejectMismatchedOrDuplicateEpochAndMalformedPayload()
    {
        foreach (var json in new[] { "private-body", "{}", Payload("UTC", Now, Now),
            Payload("UTC", Now).Replace("01:00:00", "02:00:00"),
            Payload("UTC", Now.AddMinutes(1)) })
            Assert.Equal(ForecastError.InvalidPayload, (await Fetch(json)).Error);
    }

    [Theory]
    [InlineData(401, ForecastError.Unauthorized)]
    [InlineData(403, ForecastError.Forbidden)]
    [InlineData(429, ForecastError.RateLimited)]
    public async Task NoRetriesAndRespectCooldown(int status, ForecastError error)
    {
        var handler = new WeatherHandler((_, _) =>
        {
            var response = new HttpResponseMessage((HttpStatusCode)status) { Content = new StringContent("private") };
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(90));
            return Task.FromResult(response);
        });
        using var http = new HttpClient(handler);
        var provider = new TimelineProvider(http, "dummy", clock);
        Assert.Equal(error, (await provider.FetchAsync(Point, default)).Error);
        var second = await provider.FetchAsync(Point, default);
        Assert.Equal(error, second.Error);
        Assert.DoesNotContain("private", second.ToString());
        Assert.Equal(1, handler.Calls);
        if (status == 429)
        {
            Assert.Equal(Now.AddSeconds(90), second.RetryAfterUtc);
            clock.Now = Now.AddSeconds(90);
            await provider.FetchAsync(Point, default);
            Assert.Equal(2, handler.Calls);
        }
    }

    [Fact]
    public async Task TransportTimeoutAndCancellationAreDistinct()
    {
        var handler = new WeatherHandler((_, _) => throw new TaskCanceledException("private"));
        using var http = new HttpClient(handler);
        var provider = new TimelineProvider(http, "dummy", clock);
        Assert.Equal(ForecastError.Timeout, (await provider.FetchAsync(Point, default)).Error);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => provider.FetchAsync(Point, new(true)));
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task HorizonAndMissingAreNotNearestHourFallbacks()
    {
        var json = Payload("UTC", Now, Now.AddDays(15));
        var handler = new WeatherHandler((_, _) =>
            Task.FromResult(new HttpResponseMessage { Content = new StringContent(json) }));
        using var http = new HttpClient(handler);
        using var cache = new ForecastCache(new TimelineProvider(http, "dummy", clock), clock);
        var current = new ForecastKey(Point, Now);
        var distant = new ForecastKey(Point, Now.AddHours(4));
        var beyond = new ForecastKey(Point, Now.AddDays(15));
        var results = await cache.ReadAsync([current, distant, beyond]);
        Assert.Equal(ForecastStatus.Fresh, results[current].Status);
        Assert.Equal(ForecastStatus.Missing, results[distant].Status);
        Assert.Equal(ForecastStatus.BeyondHorizon, results[beyond].Status);
        Assert.Null(results[beyond].Hour);
        Assert.Null(results[distant].Hour);
        Assert.Equal(1, handler.Calls);
    }

    [Fact]
    public async Task NetworkFailureCannotExposeUrlOrKey()
    {
        using var http = new HttpClient(new WeatherHandler((request, _) =>
            throw new HttpRequestException(request.RequestUri!.ToString())));
        var window = await new TimelineProvider(http, "private-key", clock).FetchAsync(Point, default);
        Assert.Equal(ForecastError.Transport, window.Error);
        Assert.DoesNotContain("private-key", window.ToString());
        Assert.DoesNotContain("https", window.ToString());
    }
}
