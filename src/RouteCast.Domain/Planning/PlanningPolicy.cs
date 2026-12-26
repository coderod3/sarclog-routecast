using RouteCast.Domain.Risk;

namespace RouteCast.Domain.Planning;

public enum PlanStatus { Draft, Analyzed, Scheduled, Alert, InProgress, Completed, Cancelled }

public static class PlanningPolicy
{
    public static int Month(DateTimeOffset now, TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(now, zone);
        return local.Year * 100 + local.Month;
    }

    public static bool CanReserve(string plan, int occupied) => plan switch
    {
        "Free" => occupied < 5,
        "Intermediate" => occupied < 50,
        "Scalable" => true,
        _ => false
    };

    public static bool CanCancel(PlanStatus state) =>
        state is PlanStatus.Draft or PlanStatus.Analyzed or PlanStatus.Scheduled or PlanStatus.Alert;

    public static bool CanSchedule(string plan, bool comparable, bool blocked, RiskLevel? level,
        bool acknowledged, bool available, bool rested, DateTimeOffset departure, DateTimeOffset now) =>
        plan is "Intermediate" or "Scalable" && comparable && !blocked && level.HasValue &&
        (level != RiskLevel.Critical || acknowledged) && available && rested && departure > now;
}
