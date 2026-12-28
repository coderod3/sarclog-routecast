using System.Text.RegularExpressions;
using RouteCast.Domain.Risk;

namespace RouteCast.Domain.Registry;

public enum AccountKind { Company, Producer, Independent }
public enum CargoCategory { Refrigerated, Livestock, Grain, Fragile, General }

public static class Registration
{
    public static string? Document(string? input)
    {
        if (input is null || input.Length > 24) return null;
        var value = Regex.Replace(input.Trim().ToUpperInvariant(), @"[./ -]", "");
        bool cpf = Regex.IsMatch(value, @"\A[0-9]{11}\z");
        if (!cpf && !Regex.IsMatch(value, @"\A[A-Z0-9]{12}[0-9]{2}\z")) return null;
        if (value.All(c => c == value[0])) return null;
        for (int n = value.Length - 2; n < value.Length; n++)
        {
            int sum = 0;
            for (int i = 0; i < n; i++)
            {
                int weight = cpf ? n + 1 - i : 2 + (n - 1 - i) % 8;
                sum += (value[i] - '0') * weight;
            }
            int remainder = sum % 11;
            if (value[n] - '0' != (remainder < 2 ? 0 : 11 - remainder)) return null;
        }
        return value;
    }

    public static string? Plate(string? input)
    {
        var plate = input?.Trim().ToUpperInvariant();
        return plate != null && Regex.IsMatch(plate, @"\A[A-Z]{3}-?[0-9][A-Z0-9][0-9]{2}\z")
            ? plate.Replace("-", "") : null;
    }

    public static bool Phone(string? input, out string? phone)
    {
        var value = Regex.Replace(input ?? "", @"[\s().-]", "");
        phone = value == "" ? null : value;
        return phone == null || Regex.IsMatch(phone, @"\A\+?[0-9]{8,15}\z");
    }

    public static CargoRiskProfile Defaults(CargoCategory category) => category switch
    {
        CargoCategory.Refrigerated => new(SensitivityLevel.Medium, SensitivityLevel.Medium, SensitivityLevel.Low, 35),
        CargoCategory.Livestock => new(SensitivityLevel.Medium, SensitivityLevel.High, SensitivityLevel.Medium, 30, 5),
        CargoCategory.Grain => new(SensitivityLevel.High, SensitivityLevel.Low, SensitivityLevel.Low),
        CargoCategory.Fragile => new(SensitivityLevel.Medium, SensitivityLevel.Low, SensitivityLevel.High),
        CargoCategory.General => new(SensitivityLevel.Low, SensitivityLevel.Low, SensitivityLevel.Low),
        _ => throw new ArgumentOutOfRangeException(nameof(category))
    };
}
