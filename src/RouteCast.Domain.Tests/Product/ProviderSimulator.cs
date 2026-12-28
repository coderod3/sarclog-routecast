using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Http;
using RouteCast.Domain.Routing;

namespace RouteCast.Domain.Tests.Product;

internal sealed class ProviderSimulator(TimeProvider clock) : IHttpMessageHandlerBuilderFilter
{
    public decimal Rain = 1;
    public bool WeatherDown, Realistic, Warning;
    public bool Changing;
    public int WeatherFailures;
    public TimeSpan Outage;
    private long firstWeather;
    public HttpStatusCode HereMap = HttpStatusCode.OK, Valhalla = HttpStatusCode.OK;
    public readonly ConcurrentDictionary<string, int> Calls = new();
    private int timelines;
    private const double Kph = 65, VertexMeters = 250;

    public Action<HttpMessageHandlerBuilder> Configure(Action<HttpMessageHandlerBuilder> next) => builder =>
    {
        next(builder);
        builder.PrimaryHandler = new Handler(this);
    };

    private sealed class Handler(ProviderSimulator owner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => owner.Answer(request, ct);
    }

    private async Task<HttpResponseMessage> Answer(HttpRequestMessage request, CancellationToken ct)
    {
        var host = request.RequestUri!.Host;
        Calls.AddOrUpdate(host, 1, (_, n) => n + 1);
        bool timeline = host == "weather.visualcrossing.com";
        if (timeline && Realistic && Interlocked.Increment(ref timelines) > 1)
        {
            Interlocked.Decrement(ref timelines);
            return new(HttpStatusCode.TooManyRequests);
        }
        try { return await Respond(request, host, ct); }
        finally { if (timeline && Realistic) Interlocked.Decrement(ref timelines); }
    }

    private async Task<HttpResponseMessage> Respond(HttpRequestMessage request, string host, CancellationToken ct)
    {
        var uri = request.RequestUri!;
        if (Realistic) await Task.Delay(host switch
        {
            "router.hereapi.com" => 2000,
            "weather.visualcrossing.com" => 1000,
            "smap.hereapi.com" => 400,
            "valhalla1.openstreetmap.de" => 750 + await Kilometres(request, ct) * 7,
            _ => 500
        } + Random.Shared.Next(400), ct);
        return host switch
        {
            "autosuggest.search.hereapi.com" => Places(Query(uri)["q"]),
            "generativelanguage.googleapis.com" or "api.openai.com" => new(HttpStatusCode.ServiceUnavailable),
            "router.hereapi.com" => Routes(uri),
            "fcm.googleapis.com" => await Pushed(request, ct),
            "api.stripe.com" => await Payment(request, ct),
            "smap.hereapi.com" => Surfaces(uri),
            "valhalla1.openstreetmap.de" => await Matches(request, ct),
            "weather.visualcrossing.com" => Weather(uri),
            "api.open-meteo.com" when Realistic => Alternate(uri),
            "api.open-meteo.com" => new(HttpStatusCode.ServiceUnavailable),
            "apiprevmet3.inmet.gov.br" when Warning => Alert(uri),
            "apiprevmet3.inmet.gov.br" => Text("<rss><channel><title>INMET</title></channel></rss>"),
            _ when host.StartsWith("wis2") => Text("<ListBucketResult xmlns='http://s3.amazonaws.com/doc/2006-03-01/'><IsTruncated>false</IsTruncated></ListBucketResult>"),
            _ => throw new InvalidOperationException("Unexpected external address: " + host)
        };
    }

    public readonly ConcurrentQueue<(string Address, string Vapid, int Bytes)> Pushes = new();
    public HttpStatusCode PushAnswer = HttpStatusCode.Created;
    private async Task<HttpResponseMessage> Pushed(HttpRequestMessage request, CancellationToken ct)
    {
        Pushes.Enqueue((request.RequestUri!.AbsolutePath, request.Headers.GetValues("Authorization").Single(),
            (await request.Content!.ReadAsByteArrayAsync(ct)).Length));
        return new(PushAnswer);
    }

    public readonly ConcurrentQueue<(string Path, Dictionary<string, string> Fields)> Payments = new();
    public Func<string, object?>? Billing;
    private async Task<HttpResponseMessage> Payment(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath["/v1/".Length..];
        if (Billing == null) return new(HttpStatusCode.PaymentRequired);
        var body = request.Content == null ? "" : await request.Content.ReadAsStringAsync(ct);
        Payments.Enqueue((path, body.Split('&', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Split('='))
            .ToDictionary(x => WebUtility.UrlDecode(x[0]), x => WebUtility.UrlDecode(x[1]))));
        return Billing(path) is { } answer ? new() { Content = JsonContent.Create(answer) } : new(HttpStatusCode.NotFound);
    }

    private static HttpResponseMessage Text(string body) => new() { Content = new StringContent(body) };
    private static Dictionary<string, string> Query(Uri uri) => uri.Query[1..].Split('&').Select(x => x.Split('=', 2))
        .GroupBy(x => x[0]).ToDictionary(g => g.Key, g => Uri.UnescapeDataString(g.First()[1]));
    private static Position Point(string text)
    {
        var parts = text.Split(',');
        return new(double.Parse(parts[0], CultureInfo.InvariantCulture), double.Parse(parts[1], CultureInfo.InvariantCulture));
    }

    private static HttpResponseMessage Places(string text)
    {
        (string Title, double Lat, double Lng)[] known = [("Brasília Shopping, SCN Quadra 5 Bloco A, Brasília, DF", -15.78, -47.89),
            ("Goiânia, GO", -16.68, -49.25), ("Anápolis, GO", -16.33, -48.95), ("Alexânia, GO", -16.08, -48.51),
            ("Rondonópolis, MT", -16.47, -54.64), ("Santos, SP", -23.96, -46.33), ("São Paulo, SP", -23.56, -46.65), ("Uberlândia, MG", -18.92, -48.28)];
        return new()
        {
            Content = JsonContent.Create(new
            {
                items = known.Where(k => k.Title.StartsWith(text.Split(',')[0]))
            .Select(k => new { title = k.Title, position = new { lat = k.Lat, lng = k.Lng } })
            })
        };
    }

    private HttpResponseMessage Alert(Uri uri)
    {
        var now = clock.GetUtcNow().AddSeconds(-5);
        return Text(uri.AbsolutePath.EndsWith("/rss")
            ? $"<rss><channel><title>INMET</title><lastBuildDate>{now:R}</lastBuildDate><item><link>https://apiprevmet3.inmet.gov.br/avisos/rss/1</link></item></channel></rss>"
            : $"""
              <alert xmlns="urn:oasis:names:tc:emergency:cap:1.2"><identifier>1</identifier><sender>test</sender>
              <sent>{now:O}</sent><status>Actual</status><scope>Public</scope><msgType>Alert</msgType>
              <info><headline>Grau: Grande Perigo</headline><onset>{now:O}</onset><expires>{now.AddDays(10):O}</expires>
              <area><polygon>-18,-51 -18,-45 -15,-45 -15,-51 -18,-51</polygon></area></info></alert>
              """);
    }

    private static HttpResponseMessage Routes(Uri uri)
    {
        var query = Query(uri);
        Position a = Point(query["origin"]), b = Point(query["destination"]);
        var stops = uri.Query[1..].Split('&').Where(x => x.StartsWith("via=")).Select(x => Point(Uri.UnescapeDataString(x[4..])))
            .Prepend(a).Append(b).ToArray();
        return new()
        {
            Content = JsonContent.Create(new
            {
                routes = Enumerable.Range(0, 3).Select(i => new
                { sections = stops.Zip(stops.Skip(1), (from, to) => Section(from, to, i, from.Latitude == -23.56)) })
            })
        };
    }

    private static object Section(Position a, Position b, int alternative, bool restricted)
    {
        int n = Math.Max(8, (int)(RouteSegmenter.Distance(a, b) / VertexMeters));
        var points = Enumerable.Range(0, n + 1).Select(i =>
        {
            double t = (double)i / n, bend = t is > 1d / 3 and < 2d / 3 ? Math.Sin((t * 3 - 1) * Math.PI) * alternative * .08 : 0;
            return new Position(a.Latitude + (b.Latitude - a.Latitude) * t + bend, a.Longitude + (b.Longitude - a.Longitude) * t, 100);
        }).ToArray();
        var starts = Enumerable.Range(0, n).Where(i => i % 4 == 0).ToArray();
        var spans = starts.Select(i =>
        {
            int end = Math.Min(i + 4, n);
            var meters = Enumerable.Range(i, end - i).Sum(v => RouteSegmenter.Distance(points[v], points[v + 1]));
            var id = (uint)HashCode.Combine(Math.Round(points[i].Latitude, 5), Math.Round(points[i].Longitude, 5));
            return new
            {
                offset = i,
                length = (int)meters,
                duration = (int)Math.Ceiling(meters / Kph * 3.6),
                segmentRef = $"here:cm:segment:{id}#+0..1",
                streetAttributes = new[] { "rightDrivingSide" },
                notices = restricted && i == 0 ? new[] { 0 } : []
            };
        }).ToArray();
        object Place(Position p) => new { place = new { originalLocation = new { lat = p.Latitude, lng = p.Longitude } } };
        object[] notices = restricted ? [new { title = "Violated vehicle restriction.", code = "violatedVehicleRestriction", severity = "critical",
            details = new[] { new { type = "restriction", maxGrossWeight = 5000, timeDependent = true } } }] : [];
        return new { notices, departure = Place(a), arrival = Place(b), polyline = Flexible(points), spans, summary = new { length = spans.Sum(s => s.length), duration = spans.Sum(s => s.duration) } };
    }

    private static string Flexible(Position[] points)
    {
        const string alphabet = "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789-_";
        var text = new StringBuilder();
        void Unsigned(ulong value)
        {
            for (; value > 0x1f; value >>= 5) text.Append(alphabet[(int)(value & 0x1f | 0x20)]);
            text.Append(alphabet[(int)value]);
        }
        var last = new long[3];
        void Signed(int axis, long value)
        {
            long delta = value - last[axis];
            last[axis] = value;
            Unsigned((ulong)(delta < 0 ? ~(delta << 1) : delta << 1));
        }
        Unsigned(1);
        Unsigned(5 | 3 << 4);
        foreach (var p in points)
        {
            Signed(0, (long)Math.Round(p.Latitude * 1e5));
            Signed(1, (long)Math.Round(p.Longitude * 1e5));
            Signed(2, (long)p.ElevationMeters!.Value);
        }
        return text.ToString();
    }

    private HttpResponseMessage Surfaces(Uri uri)
    {
        if (HereMap != HttpStatusCode.OK) return new(HereMap);
        return new()
        {
            Content = JsonContent.Create(new
            {
                segments = Query(uri)["segmentRefs"].Split(';').Select(r => new
                { segmentRef = r, attributes = new Dictionary<string, object> { ["LINK_ATTRIBUTE_FCN"] = new[] { new Dictionary<string, string> { ["PAVED"] = "Y" } } } })
            })
        };
    }

    private static async Task<JsonElement> Body(HttpRequestMessage request, CancellationToken ct) =>
        JsonSerializer.Deserialize<JsonElement>(await request.Content!.ReadAsStringAsync(ct));
    private static int Vertices(JsonElement body) => body.GetProperty("encoded_polyline").GetString()!.Count(c => c - 63 < 0x20) / 2;
    private static async Task<int> Kilometres(HttpRequestMessage request, CancellationToken ct) =>
        (int)(Vertices(await Body(request, ct)) * VertexMeters / 1000);

    private async Task<HttpResponseMessage> Matches(HttpRequestMessage request, CancellationToken ct)
    {
        if (Valhalla != HttpStatusCode.OK) return new(Valhalla);
        var body = await Body(request, ct);
        int count = Vertices(body);
        return new()
        {
            Content = JsonContent.Create(new
            {
                edges = new[] { new { length = 100.0, unpaved = false, surface = "paved_smooth" } },
                matched_points = Enumerable.Range(0, count).Select(i => new
                { type = "matched", edge_index = 0, distance_along_edge = (double)i / count, distance_from_trace_point = 1.0 })
            })
        };
    }

    private HttpResponseMessage Alternate(Uri uri)
    {
        var start = new DateTimeOffset(clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero).ToUnixTimeSeconds();
        var hours = Enumerable.Range(0, 16 * 24).ToArray();
        double[] Constant(double value) => hours.Select(_ => value).ToArray();
        var hourly = JsonSerializer.SerializeToElement(new
        {
            time = hours.Select(h => start + h * 3600L),
            precipitation = Constant((double)Rain),
            wind_speed_10m = Constant(8),
            wind_gusts_10m = Constant(12),
            visibility = Constant(10000),
            temperature_2m = Constant(22)
        });
        return new() { Content = JsonContent.Create(Query(uri)["latitude"].Split(',').Select(_ => new { utc_offset_seconds = 0, hourly })) };
    }

    private HttpResponseMessage Weather(Uri uri)
    {
        if (Outage > TimeSpan.Zero && Interlocked.CompareExchange(ref firstWeather, Environment.TickCount64, 0) is > 0 and var first &&
            Environment.TickCount64 - first < Outage.TotalMilliseconds) return new(HttpStatusCode.ServiceUnavailable);
        if (WeatherDown || Interlocked.Decrement(ref WeatherFailures) >= 0) return new(HttpStatusCode.ServiceUnavailable);
        var points = uri.AbsolutePath.EndsWith("timelinemulti") ? Query(uri)["locations"].Split('|') : [Uri.UnescapeDataString(uri.Segments[^1])];
        var start = new DateTimeOffset(clock.GetUtcNow().UtcDateTime.Date, TimeSpan.Zero);
        var constant = Changing ? default : Days(0);
        JsonElement Days(double longitude) => JsonSerializer.SerializeToElement(Enumerable.Range(0, 15).Select(d => new
        {
            datetime = start.AddDays(d).ToString("yyyy-MM-dd"),
            hours = Enumerable.Range(0, 24).Select(h =>
            {
                double storm = Changing ? Math.Max(0, Math.Sin((h + longitude * 2) / 24 * 2 * Math.PI)) : 0;
                return new
                {
                    datetime = $"{h:D2}:00:00",
                    datetimeEpoch = start.AddDays(d).AddHours(h).ToUnixTimeSeconds(),
                    source = "fcst",
                    precip = Changing ? Math.Round(Math.Pow(storm, 4) * 58, 1) : (double)Rain,
                    temp = 22 + Math.Round(storm * 4),
                    windspeed = 8 + Math.Round(storm * 30),
                    windgust = 12 + Math.Round(storm * 58),
                    visibility = 10 - Math.Round(storm * 8.5, 1)
                };
            })
        }));
        var rows = points.Select(p => new
        {
            latitude = Point(p).Latitude,
            longitude = Point(p).Longitude,
            timezone = "UTC",
            days = Changing ? Days(Point(p).Longitude) : constant,
            queryCost = 1
        }).ToArray();
        return new() { Content = rows.Length == 1 ? JsonContent.Create(rows[0]) : JsonContent.Create(new { locations = rows, queryCost = rows.Length }) };
    }
}
