using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace RouteCast.Api.Pavement;

public sealed record SegmentReference(string Prefix, string Id, string Direction,
    decimal Start, decimal End, string Metadata)
{
    public string Projection => FormattableString.Invariant($"{Id}#{Direction}{Start:G29}..{End:G29}");
    public static string? Expand(string? raw, JsonElement scope)
    {
        if (raw == null || raw.Length > 1024) return null;
        if (!raw.Contains('$')) return raw;
        if (!scope.TryGetProperty("refReplacements", out var dictionary) || dictionary.ValueKind != JsonValueKind.Object)
            return null;
        var text = Regex.Replace(raw, @"\$([0-9]+)", match =>
            dictionary.TryGetProperty(match.Groups[1].Value, out var replacement) &&
            replacement.ValueKind == JsonValueKind.String && replacement.GetString() is { Length: <= 256 } value
                ? value : "$");
        return text.Contains('$') || text.Length > 1024 ? null : text;
    }

    public static SegmentReference? Parse(string? raw)
    {
        if (raw is not { Length: > 0 and <= 1024 }) return null;
        var match = Regex.Match(raw,
            @"\A(?<prefix>(?:(?:hrn:here:data:[A-Za-z0-9_.:-]+|:[0-9]+):[A-Za-z0-9_-]*:[0-9]+:)?)" +
            @"(?<id>here:cm:segment:[0-9]+)#(?<sign>[+-])(?<a>[01](?:\.[0-9]{1,20})?)\.\.(?<b>[01](?:\.[0-9]{1,20})?)(?<meta>(?:,-?[0-9]+(?:\.[0-9]+)?){0,4})\z",
            RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
        if (!match.Success) return null;
        string Field(string name) => match.Groups[name].Value;
        var start = decimal.Parse(Field("a"), CultureInfo.InvariantCulture);
        var end = decimal.Parse(Field("b"), CultureInfo.InvariantCulture);
        if (start >= end || end > 1) return null;
        return new(Field("prefix"), Field("id"), Field("sign"), start, end, Field("meta"));
    }

    public bool Matches(SegmentReference other) => Id == other.Id && Direction == other.Direction &&
        (Prefix == "" || other.Prefix == "" || Prefix == other.Prefix);
}
