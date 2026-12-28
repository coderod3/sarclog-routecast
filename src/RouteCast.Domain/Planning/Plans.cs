namespace RouteCast.Domain.Planning;

public sealed record PlanTerms(string Code, string Name, int MonthlyCents, int Routes, int? ExcessCents, bool Schedules, int? Connections)
{
    public bool Allows(int occupied) => occupied < Routes || ExcessCents != null;
    public bool IsExcess(int occupied) => occupied >= Routes;

    public string? Notice(int used)
    {
        if (used == Routes) return "UsageReached";
        if (used == Routes + 1) return "UsageExcess";
        return used == (Routes * 4 + 4) / 5 ? "UsageNear" : null;
    }
}

public static class Plans
{
    public static readonly PlanTerms Free = new("Free", "Gratuito", 0, 5, null, false, 1);
    public static readonly PlanTerms Intermediate = new("Intermediate", "Intermediário", 14990, 50, null, true, null);
    public static readonly PlanTerms Scalable = new("Scalable", "Escalável", 17990, 50, 220, true, null);
    public static readonly PlanTerms[] All = [Free, Intermediate, Scalable];

    public static PlanTerms? Find(string? code) => All.SingleOrDefault(p => p.Code == code);
}
