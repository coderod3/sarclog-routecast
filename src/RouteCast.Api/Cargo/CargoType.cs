using RouteCast.Domain.Registry;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Cargo;

public sealed class CargoType
{
    public Guid CompanyId { get; set; }
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Name { get; set; } = "";
    public CargoCategory Category { get; set; }
    public required CargoRiskProfile Profile { get; set; }
}
