namespace RouteCast.Domain.Connections;

public enum OfferKind { Trip, Return, Spot }
public enum OfferStatus { Open, Filled, Closed }
public enum DemandStatus { Open, Connected, Closed }
public enum OpportunityStatus { Suggested, Interested, Connected, Declined, Expired, Closed, Cancelled }

public static class ConnectionPolicy
{
    public static int? MonthlyLimit(string plan) => Planning.Plans.Find(plan)?.Connections;

    public static bool CanConnect(string plan, int used) => MonthlyLimit(plan) is not { } limit || used < limit;

    public static OpportunityStatus Current(OpportunityStatus status, DateTimeOffset pickupAt, DateTimeOffset now) =>
        status is OpportunityStatus.Suggested or OpportunityStatus.Interested && pickupAt <= now
            ? OpportunityStatus.Expired : status;
}
