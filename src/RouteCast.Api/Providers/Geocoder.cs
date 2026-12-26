using System.Text.Json;
using Microsoft.Extensions.Caching.Memory;
using RouteCast.Api.Planning;

namespace RouteCast.Api.Providers;

public sealed class Geocoder(HttpClient http, IConfiguration config, IMemoryCache cache)
{
    private static string Label(JsonElement item)
    {
        var title = item.GetProperty("title").GetString()!.Trim();
        if (item.TryGetProperty("address", out var address) && address.ValueKind == JsonValueKind.Object &&
            address.TryGetProperty("label", out var field) && field.ValueKind == JsonValueKind.String &&
            field.GetString()?.Trim() is { Length: > 0 } label)
        {
            if (label.Contains(title, StringComparison.OrdinalIgnoreCase) && label.Length <= 150) return label;
            if (title.Length + label.Length <= 147) return title + " · " + label;
        }
        return title;
    }

    public static Place[] Parse(JsonElement root) => root.GetProperty("items").EnumerateArray()
        .Where(x => x.TryGetProperty("position", out var p) && p.ValueKind == JsonValueKind.Object &&
            p.TryGetProperty("lat", out var lat) && lat.ValueKind == JsonValueKind.Number &&
            p.TryGetProperty("lng", out var lng) && lng.ValueKind == JsonValueKind.Number &&
            x.TryGetProperty("title", out var t) && t.ValueKind == JsonValueKind.String)
        .Select(x => new Place(Label(x), x.GetProperty("position").GetProperty("lat").GetDouble(),
            x.GetProperty("position").GetProperty("lng").GetDouble()))
        .Where(p => p.Valid).Distinct().Take(6).ToArray();

    public async Task<IResult> Search(string q, CancellationToken ct)
    {
        q = q.Trim();
        if (q.Length is < 3 or > 120) return Results.BadRequest();
        var entry = "geo/" + q.ToUpperInvariant();
        if (cache.TryGetValue(entry, out Place[]? places)) return Results.Ok(places);
        var key = config["HereMaps:ApiKey"];
        if (string.IsNullOrWhiteSpace(key)) return Results.StatusCode(503);
        try
        {
            using var response = await http.GetAsync("https://autosuggest.search.hereapi.com/v1/autosuggest?" +
                "at=-15.79,-47.88&in=countryCode:BRA&lang=pt-BR&limit=6&q=" + Uri.EscapeDataString(q) +
                "&apiKey=" + Uri.EscapeDataString(key), ct);
            if (!response.IsSuccessStatusCode) return Results.StatusCode((int)response.StatusCode == 429 ? 429 : 502);
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            places = Parse(doc.RootElement);
            cache.Set(entry, places, TimeSpan.FromHours(1));
            return Results.Ok(places);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { return Results.StatusCode(502); }
    }
}
