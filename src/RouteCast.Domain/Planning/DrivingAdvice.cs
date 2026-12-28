using System.Globalization;
using RouteCast.Domain.Risk;

namespace RouteCast.Domain.Planning;

public enum Hazard { Rain, Wind, Visibility, Temperature, Warning, Road }

public static class DrivingAdvice
{
    private static readonly CultureInfo Portuguese = CultureInfo.GetCultureInfo("pt-BR");

    private static IEnumerable<(Hazard Hazard, RiskLevel Level)> Hazards(SegmentRiskResult risk)
    {
        (Hazard, RiskLevel?)[] all =
        [
            (Hazard.Visibility, risk.Visibility?.Level), (Hazard.Rain, risk.Precipitation?.Level), (Hazard.Wind, risk.Wind?.Level),
            (Hazard.Warning, risk.Warning), (Hazard.Temperature, risk.Temperature?.Level),
            (Hazard.Road, risk.RoadMinimum > risk.VibrationMinimum ? risk.RoadMinimum : risk.VibrationMinimum)
        ];
        return all.Where(x => x.Item2 > RiskLevel.Low).Select(x => (x.Item1, x.Item2!.Value)).OrderByDescending(x => x.Value);
    }

    public static string Condition(SegmentRiskResult? risk, WeatherConditions weather)
    {
        if (risk == null) return "Sem previsão para a passagem";
        var parts = Hazards(risk).Select(x => Describe(x.Hazard, weather)).OfType<string>().Take(3).ToArray();
        if (parts.Length == 0) return "Tempo sem restrição";
        var text = string.Join(", ", parts);
        return char.ToUpper(text[0], Portuguese) + text[1..];
    }

    private static string? Describe(Hazard hazard, WeatherConditions w)
    {
        string Number(decimal value, string format = "0") => value.ToString(format, Portuguese);
        decimal? wind = w.WindGustKph > (w.WindSpeedKph ?? 0) ? w.WindGustKph : w.WindSpeedKph ?? w.WindGustKph;
        return hazard switch
        {
            Hazard.Rain => w.PrecipitationMmPerHour is { } rain ? $"chuva de {Number(rain, "0.#")} mm/h" : null,
            Hazard.Wind => wind is { } gust ? $"rajada de {Number(gust)} km/h" : null,
            Hazard.Visibility => w.VisibilityMeters is { } meters
                ? "visibilidade de " + (meters < 1000 ? $"{Number(meters)} m" : $"{Number(meters / 1000, "0.#")} km") : null,
            Hazard.Temperature => w.TemperatureCelsius is { } celsius ? $"{Number(celsius)} °C" : null,
            Hazard.Warning => w.OfficialWarning switch
            {
                OfficialWeatherWarning.Yellow => "aviso amarelo do INMET",
                OfficialWeatherWarning.Orange => "aviso laranja do INMET",
                OfficialWeatherWarning.Red => "aviso vermelho do INMET",
                _ => null
            },
            _ => "pista sem pavimento ou irregular"
        };
    }

    public static string? Recommend(RiskLevel? level, SegmentRiskResult? risk)
    {
        if (level == null || risk == null) return "Não há previsão para este trecho. Redobre a atenção.";
        if (level == RiskLevel.Low) return null;
        var hazard = Hazards(risk).Select(x => (Hazard?)x.Hazard).FirstOrDefault() ?? Hazard.Road;
        if (level == RiskLevel.Critical)
            return hazard == Hazard.Temperature
                ? "Pare em local seguro antes do trecho, confira a carga e fale com o gestor."
                : "Pare em local seguro antes do trecho e fale com o gestor sobre esperar ou mudar o caminho.";
        bool high = level == RiskLevel.High;
        return hazard switch
        {
            Hazard.Rain => high ? "Reduza bem a velocidade, aumente a distância e evite frear forte. Se piorar, pare em local seguro."
                : "Reduza a velocidade e mantenha distância.",
            Hazard.Wind => high ? "Reduza a velocidade e não ultrapasse. Se o caminhão balançar, pare em local abrigado."
                : "Segure firme o volante e evite ultrapassar.",
            Hazard.Visibility => high ? "Reduza bem a velocidade e use farol baixo. Se não enxergar, espere em um posto, nunca no acostamento."
                : "Reduza a velocidade, use farol baixo e mantenha distância.",
            Hazard.Temperature => high ? "Confira a temperatura da carga antes do trecho e avise o gestor se sair do limite."
                : "Confira a temperatura da carga na próxima parada.",
            Hazard.Warning => high ? "Reduza a velocidade. Se o tempo fechar, espere em local seguro." : "Siga com cuidado e acompanhe o tempo.",
            _ => "Siga devagar e confira a amarração da carga na próxima parada."
        };
    }
}
