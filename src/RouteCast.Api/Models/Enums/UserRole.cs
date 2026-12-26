using System.ComponentModel.DataAnnotations;

namespace RouteCast.Api.Models.Enums
{
    public enum UserRole
    {
        Administrator = 0,
        User = 1,
        Manager = 10,
        Driver = 11
    }
}