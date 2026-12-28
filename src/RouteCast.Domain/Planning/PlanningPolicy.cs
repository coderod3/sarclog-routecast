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

    public static bool CanReserve(string plan, int occupied) => Plans.Find(plan)?.Allows(occupied) == true;

    public static bool CanCancel(PlanStatus state) =>
        state is PlanStatus.Draft or PlanStatus.Analyzed or PlanStatus.Scheduled or PlanStatus.Alert;

    public static bool CanSchedule(string plan, bool comparable, bool blocked, RiskLevel? level,
        bool acknowledged, bool available, bool rested, DateTimeOffset departure, DateTimeOffset now) =>
        Plans.Find(plan)?.Schedules == true && comparable && !blocked && level.HasValue &&
        (level != RiskLevel.Critical || acknowledged) && available && rested && departure > now;
}
