using System.Globalization;
using System.Text.Json;
using System.Xml;
using System.Xml.Linq;
using RouteCast.Domain.Risk;
using RouteCast.Domain.Routing;
using RouteCast.Domain.Weather;

namespace RouteCast.Api.Weather;

public sealed record InmetNotice(string Id, OfficialWeatherWarning Color, DateTimeOffset From,
    DateTimeOffset Until, Position[][] Areas)
{
    public string Source { get; init; } = "INMET RSS/CAP";
    public DateTimeOffset Retrieved { get; init; }
    private readonly double west = Areas.Min(a => a.Min(p => p.Longitude));
    private readonly double east = Areas.Max(a => a.Max(p => p.Longitude));
    private readonly double south = Areas.Min(a => a.Min(p => p.Latitude));
    private readonly double north = Areas.Max(a => a.Max(p => p.Latitude));

    public bool Overlaps(RouteSampling grid, int segment) => grid.Overlaps(segment, west, east, south, north);
}

public sealed record InmetSnapshot(DateTimeOffset Retrieved, bool Complete, InmetNotice[] Notices)
{
    public int MissingDocuments { get; init; }
    public bool ListingUnfinished { get; init; }
    internal HashSet<string> Removed { get; init; } = [];
    public InmetNotice? Match(WeatherSample sample, TimeSpan offset, RouteSampling grid)
    {
        var end = sample.StartUtc + sample.DrivingDuration;
        foreach (var notice in Notices)
        {
            if (notice.From >= end || notice.Until <= sample.StartUtc) continue;
            if (!notice.Overlaps(grid, sample.SegmentIndex)) continue;
            var a = offset + (notice.From > sample.StartUtc ? notice.From - sample.StartUtc : TimeSpan.Zero);
            var b = offset + (notice.Until < end ? notice.Until - sample.StartUtc : sample.DrivingDuration);
            var path = grid.Clip(sample.SegmentIndex, a, b);
            if (notice.Areas.Any(area => Intersects(path, area))) return notice;
        }
        return null;
    }

    public static bool Intersects(Position[] path, Position[] ring)
    {
        static double Side(Position a, Position b, Position c) =>
            (b.Longitude - a.Longitude) * (c.Latitude - a.Latitude) -
            (b.Latitude - a.Latitude) * (c.Longitude - a.Longitude);
        static bool Overlap(double a, double b, double c, double d) =>
            Math.Max(Math.Min(a, b), Math.Min(c, d)) <= Math.Min(Math.Max(a, b), Math.Max(c, d));
        var start = path[0];
        bool inside = false;
        for (int i = 1; i < ring.Length; i++)
        {
            var a = ring[i - 1];
            var b = ring[i];
            if ((a.Latitude > start.Latitude) != (b.Latitude > start.Latitude) &&
                (Side(a, b, start) > 0) == (b.Latitude > a.Latitude)) inside = !inside;
            for (int j = 1; j < path.Length; j++)
            {
                var c = path[j - 1];
                var d = path[j];
                if (Overlap(a.Longitude, b.Longitude, c.Longitude, d.Longitude) &&
                    Overlap(a.Latitude, b.Latitude, c.Latitude, d.Latitude) &&
                    Side(a, b, c) * Side(a, b, d) <= 0 && Side(c, d, a) * Side(c, d, b) <= 0) return true;
            }
        }
        return inside;
    }
}

public sealed class Inmet(HttpClient http, TimeProvider clock, bool useGlobalCache = false)
{
    private const string Feed = "https://apiprevmet3.inmet.gov.br/avisos/rss";
    private static readonly XNamespace Cap = "urn:oasis:names:tc:emergency:cap:1.2";
    private readonly SemaphoreSlim gate = new(1);
    private InmetSnapshot? cached;
    private DateTimeOffset next;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, (string Tag, XElement Cap)> objects = new();

    public async Task<InmetSnapshot> ReadAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow();
            if (cached != null && now < next) return cached;
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            budget.CancelAfter(TimeSpan.FromSeconds(10));
            var details = new System.Collections.Concurrent.ConcurrentDictionary<string, XElement>();
            try
            {
                var rss = await Xml(Feed, budget.Token);
                var channel = rss.Element("channel") ?? throw new InvalidDataException();
                var items = channel.Elements("item").ToArray();
                if (items.Length > 100 || channel.Element("title") == null) throw new InvalidDataException();
                var links = items.Select(item => item.Element("link")?.Value.Trim() ?? "").Distinct().ToArray();
                var documents = new System.Collections.Concurrent.ConcurrentBag<XElement>();
                try
                {
                    await Parallel.ForEachAsync(links, new ParallelOptions
                    {
                        CancellationToken = budget.Token,
                        MaxDegreeOfParallelism = 4
                    }, async (link, token) =>
                    {
                        if (!link.StartsWith(Feed + "/", StringComparison.Ordinal) ||
                            link.Length <= Feed.Length + 1 || !link[(Feed.Length + 1)..].All(char.IsAsciiDigit)) return;
                        try { var cap = await Xml(link, token); details[link] = cap; documents.Add(cap); }
                        catch (Exception e) when (e is HttpRequestException or IOException or XmlException or InvalidDataException) { }
                    });
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
                var result = Parse(documents, now);
                var recent = DateTimeOffset.TryParse(channel.Element("lastBuildDate")?.Value ?? channel.Element("pubDate")?.Value,
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out var stamp) &&
                    stamp <= clock.GetUtcNow().AddSeconds(1) && now - stamp < TimeSpan.FromMinutes(30);
                var prior = cached;
                cached = result with
                {
                    MissingDocuments = links.Length - documents.Count,
                    Complete = result.Complete && documents.Count == links.Length &&
                    recent && documents.Count == items.Length
                };
                if (!cached.Complete) cached = Retain(cached, prior, now);
            }
            catch (Exception e) when (e is HttpRequestException or IOException or XmlException or InvalidDataException
                or OperationCanceledException or InvalidOperationException)
            {
                ct.ThrowIfCancellationRequested();
                cached = Retain(new(now, false, []), cached, now);
            }
            if (!cached.Complete && useGlobalCache)
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeout.CancelAfter(TimeSpan.FromSeconds(6));
                try
                {
                    var wis = FromGlobalCache(now, timeout.Token);
                    var active = await FromActive(now, details, timeout.Token);
                    var supplement = Merge(active, await wis, now);
                    cached = Merge(cached, supplement, now);
                }
                catch (Exception ex) when (ex is HttpRequestException or IOException or XmlException or InvalidDataException or OperationCanceledException)
                {
                    ct.ThrowIfCancellationRequested();
                }
            }
            next = now.AddMinutes(cached.Complete || cached.Notices.Length > 0 ? 5 : 1);
            return cached;
        }
        finally { gate.Release(); }
    }

    private static InmetSnapshot Merge(InmetSnapshot first, InmetSnapshot extra, DateTimeOffset now) =>
        Retain(first with
        {
            Complete = false,
            Removed = first.Removed.Union(extra.Removed).ToHashSet(),
            MissingDocuments = first.MissingDocuments + extra.MissingDocuments,
            ListingUnfinished = first.ListingUnfinished || extra.ListingUnfinished
        }, extra, now);

    private async Task<InmetSnapshot> FromActive(DateTimeOffset now, IReadOnlyDictionary<string, XElement> details, CancellationToken ct)
    {
        var documents = new System.Collections.Concurrent.ConcurrentBag<XElement>();
        int expected = 0;
        bool unfinished = true;
        try
        {
            using var request = Request("https://apiprevmet3.inmet.gov.br/avisos/ativos", "application/json");
            using var response = await http.SendAsync(request, ct);
            response.EnsureSuccessStatusCode();
            var bytes = await response.Content.ReadAsByteArrayAsync(ct);
            if (bytes.Length > 2000000) throw new InvalidDataException();
            using var json = JsonDocument.Parse(bytes);
            var rows = new Dictionary<int, (int Version, JsonElement Row)>();
            foreach (var key in new[] { "hoje", "futuro" })
                foreach (var row in json.RootElement.GetProperty(key).EnumerateArray())
                {
                    if (!row.TryGetProperty("id_aviso", out var alert) || !alert.TryGetInt32(out var id) ||
                        !row.TryGetProperty("id_sequencia", out var seq) || !seq.TryGetInt32(out var version)) continue;
                    if (!rows.TryGetValue(id, out var prior) || prior.Version < version) rows[id] = (version, row);
                }
            unfinished = false;
            expected = rows.Count;
            await Parallel.ForEachAsync(rows.Values, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 3 },
                async (item, token) =>
                {
                    try
                    {
                        var row = item.Row;
                        var id = row.GetProperty("id").GetInt32();
                        if (id <= 0) return;
                        var url = Feed + "/" + id.ToString(CultureInfo.InvariantCulture);
                        var doc = details.TryGetValue(url, out var known) ? known : await Xml(url, token);
                        if ((string?)doc.Element(Cap + "identifier") != row.GetProperty("codigo").GetString()) return;
                        if ((string?)doc.Element(Cap + "msgType") != "Cancel" && !IndexMatches(row, doc)) return;
                        documents.Add(doc);
                    }
                    catch (Exception ex) when (SourceFailure(ex)) { }
                });
        }
        catch (Exception ex) when (SourceFailure(ex) || ex is OperationCanceledException) { }
        return ParsedSource(documents, now, "INMET ativos/CAP") with
        { Complete = false, MissingDocuments = expected - documents.Count, ListingUnfinished = unfinished };
    }

    private static bool IndexMatches(JsonElement row, XElement doc)
    {
        var info = doc.Element(Cap + "info");
        if (row.GetProperty("encerrado").GetBoolean() || info == null) return false;
        foreach (var (index, cap) in new[] { ("inicio", "onset"), ("fim", "expires") })
            if (!DateTimeOffset.TryParse((string?)info.Element(Cap + cap), CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var time) || time.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) !=
                row.GetProperty(index).GetString()) return false;
        using var polygon = JsonDocument.Parse(row.GetProperty("poligono").GetString() ?? "");
        if (polygon.RootElement.GetProperty("type").GetString() != "Polygon") return false;
        var ring = polygon.RootElement.GetProperty("coordinates")[0];
        var pairs = info.Descendants(Cap + "polygon").FirstOrDefault()?.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        if (pairs == null || ring.GetArrayLength() != pairs.Length) return false;
        for (int i = 0; i < pairs.Length; i++)
        {
            var xy = pairs[i].Split(',');
            if (xy.Length != 2 || !decimal.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lat) ||
                !decimal.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var lon) ||
                decimal.Abs(lat - ring[i][1].GetDecimal()) > .000001m || decimal.Abs(lon - ring[i][0].GetDecimal()) > .000001m) return false;
        }
        return true;
    }

    private static bool SourceFailure(Exception ex) => ex is HttpRequestException or IOException or XmlException or
        InvalidDataException or JsonException or KeyNotFoundException or InvalidOperationException or FormatException or
        IndexOutOfRangeException or OverflowException;

    private static InmetSnapshot ParsedSource(IEnumerable<XElement> documents, DateTimeOffset now, string source)
    {
        var snapshot = Parse(documents, now);
        return snapshot with { Notices = snapshot.Notices.Select(n => n with { Source = source }).ToArray() };
    }

    private static InmetSnapshot Retain(InmetSnapshot snapshot, InmetSnapshot? last, DateTimeOffset now)
    {
        var removed = snapshot.Removed.Union(last?.Removed ?? []).ToHashSet();
        var notices = snapshot.Notices.Concat(last?.Notices ?? [])
            .Where(n => n.Until > now && !removed.Contains(n.Id)).DistinctBy(n => n.Id)
            .OrderByDescending(n => n.Color).ToArray();
        return snapshot with { Notices = notices, Removed = removed };
    }

    private async Task<InmetSnapshot> FromGlobalCache(DateTimeOffset now, CancellationToken ct)
    {
        const string host = "https://wis2globalcache.s3.us-east-1.amazonaws.com/";
        const string prefix = "data/br-inmet/data/core/weather/advisories-warnings/";
        XNamespace s3 = "http://s3.amazonaws.com/doc/2006-03-01/";
        var documents = new System.Collections.Concurrent.ConcurrentBag<XElement>();
        var tokens = new HashSet<string>();
        var seen = new HashSet<string>();
        string? continuation = null;
        bool unfinished = true;
        try
        {
            do
            {
                var listing = await Xml(host + "?list-type=2&max-keys=100&prefix=" + prefix +
                    (continuation == null ? "" : "&continuation-token=" + Uri.EscapeDataString(continuation)), ct);
                if (listing.Name != s3 + "ListBucketResult") throw new InvalidDataException();
                var items = listing.Elements(s3 + "Contents").Select(x => (Key: (string?)x.Element(s3 + "Key"), Tag: (string?)x.Element(s3 + "ETag")))
                    .Where(x => x.Key != null && x.Key.StartsWith(prefix, StringComparison.Ordinal) &&
                        System.Text.RegularExpressions.Regex.IsMatch(x.Key[prefix.Length..], @"\AINMET-ALERT-[0-9]+_[0-9]{8}\.xml\z") && seen.Add(x.Key)).ToArray();
                await Parallel.ForEachAsync(items, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 }, async (item, token) =>
                {
                    try
                    {
                        if (item.Tag != null && objects.TryGetValue(item.Key!, out var prior) && prior.Tag == item.Tag) documents.Add(prior.Cap);
                        else
                        {
                            var cap = await Xml(host + item.Key, token);
                            if (item.Tag != null) objects[item.Key!] = (item.Tag, cap);
                            documents.Add(cap);
                        }
                    }
                    catch (Exception e) when (e is HttpRequestException or IOException or XmlException or InvalidDataException) { }
                });
                if ((string?)listing.Element(s3 + "IsTruncated") != "true") { unfinished = false; break; }
                continuation = (string?)listing.Element(s3 + "NextContinuationToken");
                if (string.IsNullOrEmpty(continuation) || !tokens.Add(continuation)) throw new InvalidDataException();
            } while (!ct.IsCancellationRequested);
            if (!ct.IsCancellationRequested) foreach (var key in objects.Keys.Where(k => !seen.Contains(k))) objects.TryRemove(key, out _);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or XmlException or InvalidDataException or OperationCanceledException) { }
        return ParsedSource(documents, now, "INMET WIS2/CAP") with
        { Complete = false, ListingUnfinished = unfinished, MissingDocuments = seen.Count - documents.Count };
    }

    private static HttpRequestMessage Request(string uri, string accept)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.UserAgent.ParseAdd("RouteCast/1.0 (TCC; avisos meteorologicos)");
        request.Headers.Accept.ParseAdd(accept);
        request.Headers.ConnectionClose = true;
        return request;
    }

    private async Task<XElement> Xml(string uri, CancellationToken ct)
    {
        using var request = Request(uri, "*/*");
        using var response = await http.SendAsync(request, ct);
        response.EnsureSuccessStatusCode();
        using var reader = XmlReader.Create(await response.Content.ReadAsStreamAsync(ct), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 2000000
        });
        return XElement.Load(reader);
    }

    public static InmetSnapshot Parse(IEnumerable<XElement> documents, DateTimeOffset now)
    {
        var notices = new List<InmetNotice>();
        var removed = new HashSet<string>();
        bool complete = true;
        static string Field(XElement node, string key) => node.Element(Cap + key)?.Value.Trim() ?? "";
        static DateTimeOffset Time(string value)
        {
            if (!System.Text.RegularExpressions.Regex.IsMatch(value, @"(Z|[+-]\d\d:\d\d)$")) throw new FormatException();
            return XmlConvert.ToDateTimeOffset(value).ToUniversalTime();
        }
        foreach (var doc in documents)
        {
            try
            {
                if (doc.Name != Cap + "alert") throw new FormatException();
                if (Field(doc, "status") is "Test" or "Exercise") continue;
                if (Field(doc, "status") != "Actual" || Field(doc, "scope") != "Public") throw new FormatException();
                var id = Field(doc, "identifier");
                var sender = Field(doc, "sender");
                var sent = Time(Field(doc, "sent"));
                if (id.Length == 0 || sender.Length == 0 || sent > now) throw new FormatException();
                var superseded = new List<string>();
                var type = Field(doc, "msgType");
                if (type is "Update" or "Cancel")
                {
                    var refs = Field(doc, "references").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (refs.Length == 0) throw new FormatException();
                    foreach (var reference in refs)
                    {
                        var parts = reference.Split(',');
                        if (parts.Length != 3 || parts[0] != sender || Time(parts[2]) > sent) throw new FormatException();
                        if (parts[1].Length == 0) throw new FormatException();
                        superseded.Add(sender + "/" + parts[1]);
                    }
                    if (type == "Cancel") { removed.UnionWith(superseded); continue; }
                }
                else if (type != "Alert") throw new FormatException();
                var info = doc.Elements(Cap + "info").FirstOrDefault(i =>
                    Field(i, "language") is "" or "pt" or "pt-BR") ?? throw new FormatException();
                var until = Time(Field(info, "expires"));
                if (until <= now) continue;
                var from = new[] { "effective", "onset" }.Select(k => Field(info, k))
                    .Where(v => v.Length > 0).Select(Time).Append(sent).Max();
                if (from >= until) throw new FormatException();
                var text = Field(info, "headline").ToLowerInvariant();
                var published = info.Elements(Cap + "parameter")
                    .FirstOrDefault(p => Field(p, "valueName") == "ColorRisk");
                var color = (published == null ? "" : Field(published, "value").ToUpperInvariant()) switch
                {
                    "#FFFE00" or "#FFFF00" => OfficialWeatherWarning.Yellow,
                    "#F96602" or "#FFA500" => OfficialWeatherWarning.Orange,
                    "#FF0000" => OfficialWeatherWarning.Red,
                    _ => text.Contains("grande perigo") || text.Contains("vermelho") ? OfficialWeatherWarning.Red :
                    text.Contains("perigo potencial") || text.Contains("amarelo") ? OfficialWeatherWarning.Yellow :
                    text.Contains("grau: perigo") || text.Contains("laranja") ? OfficialWeatherWarning.Orange :
                    throw new FormatException()
                };
                var areas = info.Elements(Cap + "area").ToArray();
                if (areas.Length == 0 || areas.Any(a => !a.Elements(Cap + "polygon").Any())) throw new FormatException();
                var polygons = areas.SelectMany(a => a.Elements(Cap + "polygon")).Select(p =>
                {
                    var ring = p.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(pair =>
                    {
                        var xy = pair.Split(',');
                        if (xy.Length != 2 || !double.TryParse(xy[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var y)
                            || !double.TryParse(xy[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var x)
                            || !(Math.Abs(x) <= 180 && Math.Abs(y) <= 90)) throw new FormatException();
                        return new Position(y, x);
                    }).ToArray();
                    if (ring.Length is < 4 or > 20000 || ring[0] != ring[^1]) throw new FormatException();
                    return ring;
                }).ToArray();
                removed.UnionWith(superseded);
                notices.Add(new(sender + "/" + id, color, from, until, polygons) { Retrieved = now });
            }
            catch (Exception e) when (e is FormatException or ArgumentException or OverflowException)
            {
                complete = false;
            }
        }
        return new(now, complete, notices.Where(n => !removed.Contains(n.Id)).DistinctBy(n => n.Id).OrderByDescending(n => n.Color)
            .ThenBy(n => n.Id, StringComparer.Ordinal).ToArray())
        { Removed = removed };
    }
}
