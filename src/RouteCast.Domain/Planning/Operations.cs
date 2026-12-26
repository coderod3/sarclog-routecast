using RouteCast.Domain.Risk;

namespace RouteCast.Domain.Planning;

public record Bulletin(string Identity, int Segment, OfficialWeatherWarning Severity,
    DateTimeOffset From, DateTimeOffset Until);

public static class Operations
{
    public static string? Alert(RiskLevel baseline, decimal approved, RiskLevel level, decimal index,
        IEnumerable<Bulletin> previous, IEnumerable<Bulletin> current)
    {
        if (level > baseline && level >= RiskLevel.High) return "WorseBand";
        if (index - approved >= 25m) return "IndexIncrease";
        return current.Except(previous).Any(b => b.Severity is OfficialWeatherWarning.Orange or OfficialWeatherWarning.Red)
            ? "NewWarning" : null;
    }

    public static IEnumerable<DateTimeOffset> Checks(DateTimeOffset approval, DateTimeOffset departure, TimeSpan interval)
    {
        if (interval <= TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(interval));
        if (approval >= departure) yield break;
        var final = departure.AddHours(-2);
        for (var at = approval + interval; at < final; at += interval) yield return at;
        yield return approval < final ? final : approval;
    }

    public static DateTimeOffset Shift(DateTimeOffset time, DateTimeOffset planned, DateTimeOffset actual) =>
        time + (actual - planned);

    public static bool Notify(RiskLevel? level) => level >= RiskLevel.High;
}
