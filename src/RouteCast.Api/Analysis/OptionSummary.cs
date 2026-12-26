using System.Globalization;
using RouteCast.Api.Weather;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Analysis;

public sealed record OptionMetrics(int Index, bool Comparable, bool Recommended, long DrivingTicks, long CoveredTicks,
    Dictionary<string, long> FreshTicks, double CoveredMeters, string[] Missing, bool Recoverable, string? Issue,
    DateTimeOffset? RetryAfter, double WeatherPercent, double RoadPercent, double AlertsPercent,
    RiskLevel? MeteorologicalPeak, OfficialWeatherWarning? Warning, int Stops, string Summary);

public static class OptionSummary
{
    private static readonly CultureInfo Pt = CultureInfo.GetCultureInfo("pt-BR");
    private static readonly string[] Levels = ["baixo", "moderado", "alto", "crítico"];

    public static OptionMetrics Describe(AnalysisReport report, RouteReport route, CandidateReport c, int index)
    {
        var ticks = c.Segments.Sum(s => (double)s.Driving.Ticks);
        double Coverage(Func<SegmentReport, TimeSpan> period) =>
            ticks == 0 ? 0 : Math.Clamp(100 * c.Segments.Sum(s => (double)period(s).Ticks) / ticks, 0, 100);
        var total = c.Segments.Sum(s => s.Meters);
        var known = c.Segments.Sum(s => Math.Clamp(s.Meters - s.Road.UnknownMeters, 0, s.Meters));
        var comparable = c.Comparable && !route.Blocked && c.Feasible;
        var missing = new List<string>();
        if (c.Segments.Any(s => s.Road.Type == null && s.Road.UnknownMeters > 0)) missing.Add("pavimentação");
        else if (!c.RoadComplete) missing.Add("classificação viária");
        missing.AddRange(c.Segments.SelectMany(s => s.Missing).Distinct());
        if (!c.AlertsComplete) missing.Add("avisos oficiais");
        var forecasts = c.Segments.SelectMany(s => s.Forecasts).ToArray();
        var issue = route.Blocked || !c.Feasible ? null : Issue(c, forecasts);
        return new(index, comparable, comparable && report.Best.Any(b => b.Route == route.Route && b.Shift == c.Shift),
            c.Risk.Driving.Ticks, c.Segments.Sum(s => s.FreshEssential.Ticks), c.FreshTicks,
            c.Segments.Sum(s => s.Meters * s.FreshEssential.Ticks / s.Driving.Ticks), [.. missing],
            c.Feasible && !c.BeyondHorizon && forecasts.Any(ForecastProgress.Recoverable), issue,
            forecasts.Max(f => f.RetryAfterUtc), Coverage(s => s.FreshEssential),
            total <= 0 ? 0 : c.Segments.All(s => s.Road.UnknownMeters == 0) ? 100 : 100 * known / total,
            Coverage(s => s.Alerts), c.Segments.Max(s => s.MeteorologicalPeak), forecasts.Max(f => f.Notice?.Color),
            c.Stops.Length, Summary(report, route, c));
    }

    private static string? Issue(CandidateReport c, ForecastResult[] forecasts)
    {
        var errors = forecasts.Where(f => f.Status != ForecastStatus.Fresh).Select(f => f.Error).ToHashSet();
        var issue = c.WeatherComplete ? null :
            c.BeyondHorizon ? "Viagem fora do horizonte da previsão. Consulte mais perto da partida." :
            errors.Contains(ForecastError.Unauthorized) || errors.Contains(ForecastError.Forbidden)
                ? "Acesso à previsão recusado pelo provedor. Verifique a configuração da conta." :
            errors.Contains(ForecastError.InvalidPayload) ? "Resposta meteorológica inválida. Confira a integração antes de repetir." :
            errors.Contains(ForecastError.Budget) ? "Saldo de consultas esgotado. Aguarde a renovação antes de analisar novamente." :
            errors.Contains(ForecastError.RateLimited) ? "Limite temporário do provedor. Aguarde para retomar." :
            errors.Contains(ForecastError.Timeout) ? "Tempo de espera esgotado. Tente retomar a consulta." :
            forecasts.Any(f => f.Status == ForecastStatus.Missing)
                ? "Hora de previsão ausente para a passagem. Retome a consulta quando houver atualização." :
            errors.Any(e => e != ForecastError.None) ? "Falha de comunicação. Tente retomar a consulta." :
            "Sem previsão aplicável em parte ou em todo o percurso. Experimente outro horário.";
        var alternate = forecasts.Select(f => f.AlternateIssue).OfType<string>().Distinct().Select(code => code switch
        {
            "RateLimited" => "limite temporário",
            "Quota" => "cota diária local",
            "InvalidPayload" => "resposta inválida",
            "Transport" => "falha de comunicação",
            _ => "variáveis ausentes"
        }).ToArray();
        return alternate.Length == 0 ? issue : (issue + " Open-Meteo · " + string.Join(", ", alternate) + ".").Trim();
    }

    public static string Summary(AnalysisReport report, RouteReport route, CandidateReport c)
    {
        if (route.Blocked) return "";
        if (!c.Feasible) return "O horário não é viável. Revise a data e as paradas da jornada.";
        var peak = c.Segments.Max(s => s.MeteorologicalPeak);
        var weather = peak.HasValue ? $"Pico meteorológico {Levels[(int)peak.Value]}. " : "Sem pico meteorológico disponível. ";
        var rest = c.Stops.Length switch
        {
            0 => route.ContinuousWarning ? "Condução contínua prolongada. Revise as paradas. " : "",
            1 => "Uma parada prevista. ",
            _ => $"{c.Stops.Length} paradas previstas. "
        };
        var rows = c.Segments.SelectMany(s => s.Forecasts).ToArray();
        var hours = rows.Select(f => f.Hour).OfType<ForecastHour>().ToArray();
        string Local(DateTimeOffset date) => date.ToOffset(TimeSpan.FromHours(-3)).ToString("dd/MM HH:mm", Pt);
        var source = hours.Length == 0 ? "" : $"{string.Join(" / ", hours.Select(h => h.Provider).Distinct())} · " +
            $"previsão {Local(hours.Min(h => h.ValidUtc))} a {Local(hours.Max(h => h.ValidUtc))} · " +
            $"consulta {Local(hours.Min(h => h.RetrievedUtc))} a {Local(hours.Max(h => h.RetrievedUtc))} (Brasília). ";
        var contributors = hours.Where(h => h.FieldSources != null).SelectMany(h => h.FieldSources!).Distinct().OrderBy(p => p.Key);
        if (contributors.Any()) source += "Fontes por variável: " + string.Join(", ", contributors.Select(p => (p.Key switch
        { "rain" => "chuva", "gust" => "rajada", "wind" => "vento", "visibility" => "visibilidade", _ => "temperatura" }) + " · " + p.Value)) + ". ";
        if (contributors.Any(p => p.Value == OpenMeteo.ProviderName)) source += "Open-Meteo (open-meteo.com, CC BY 4.0). ";
        if (rows.Any(f => f.Status == ForecastStatus.Stale)) source += "Inclui previsão vencida. ";
        var warning = rows.Where(f => f.Notice != null).MaxBy(f => f.Notice!.Color);
        if (warning?.Notice is { } notice)
        {
            string[] colors = ["", "amarelo", "laranja", "vermelho"];
            source += $"{notice.Source ?? "INMET"} · {colors[(int)notice.Color]} · {Local(notice.From)} a {Local(notice.Until)}. ";
        }
        if (c.Risk.Index == null) return rest + source + "Sem fatores suficientes para comparar.";
        var ir = $"IR {c.Risk.Index.Value.ToString("N2", Pt)} · {Levels[(int)c.Risk.Maximum!.Value]}. ";
        var compared = report.Routes.Count(r => !r.Blocked && r.Candidates.Any(x => x.Comparable && x.Feasible));
        var recommendation = report.Best.Any(b => b.Route == route.Route && b.Shift == c.Shift)
            ? compared == 1 ? "Melhor horário desta rota. Sem outra rota comparável." : $"Menor índice entre {compared} de {report.Routes.Length} rotas."
            : !c.Comparable ? "Fora da comparação por falta de previsão." : "Compare com a opção de menor índice.";
        if (c.Comparable && !c.ApprovalEvidence) recommendation += " Dados parciais: ainda não pode ser programada.";
        return ir + weather + rest + source + recommendation;
    }

    public static string Explain(SegmentReport segment)
    {
        var peak = segment.MeteorologicalPeak;
        var weather = peak.HasValue ? $"Pico meteorológico {Levels[(int)peak.Value]}. " : "";

        if (!segment.Road.FullCoverage) weather += "Via sem classificação integral. ";
        int i = segment.PeakIndex;
        if (i < 0) return "Nenhuma leitura meteorológica aplicável no horário de passagem. Confira a cobertura e as fontes.";
        var worst = segment.Factors[i]!;
        var h = segment.Forecasts[i].Hour;
        if (h != null) weather += $"Previsão de {h.ValidUtc.ToOffset(TimeSpan.FromHours(-3)):dd/MM HH:mm} (Brasília). ";
        if (worst.OverallLevel == RiskLevel.Low) return weather + "Risco baixo nos fatores avaliados.";
        var reasons = new List<string>();
        void Factor(string name, FactorRisk? factor)
        {
            if (factor == null || factor.Level != worst.OverallLevel) return;
            var causes = new List<string>();
            if (factor.AppliedIncrement > 0)
            {
                if (factor.Reasons.HasFlag(AdjustmentReason.SharedRoadCondition)) causes.Add("ajuste comum às vias possíveis");
                if (factor.Reasons.HasFlag(AdjustmentReason.SingleRoad)) causes.Add("pista simples");
                if (factor.Reasons.HasFlag(AdjustmentReason.Mountain)) causes.Add("serra");
                if (factor.Reasons.HasFlag(AdjustmentReason.OpenBody)) causes.Add("carroceria aberta");
                if (factor.Reasons.HasFlag(AdjustmentReason.HighClosedVehicle)) causes.Add("veículo alto fechado");
                if (factor.Reasons.HasFlag(AdjustmentReason.SensitiveCargo)) causes.Add("sensibilidade da carga");
            }
            reasons.Add(causes.Count == 0 ? name : $"{name} ({string.Join(", ", causes)})");
        }
        Factor($"chuva {h?.PrecipitationMmPerHour?.ToString("G29", Pt)} mm/h", worst.Precipitation);
        Factor($"vento ou rajada {new[] { h?.WindKph, h?.GustKph }.Max()?.ToString("G29", Pt)} km/h", worst.Wind);
        Factor($"visibilidade {h?.VisibilityMeters?.ToString("G29", Pt)} m", worst.Visibility);
        Factor($"temperatura {h?.TemperatureCelsius?.ToString("G29", Pt)} °C", worst.Temperature);
        if (worst.RoadMinimum == worst.OverallLevel) reasons.Add("piso de risco da via");
        if (worst.VibrationMinimum == worst.OverallLevel) reasons.Add("vibração da carga");
        if (worst.Warning == worst.OverallLevel) reasons.Add("aviso oficial");
        return weather + $"Risco {Levels[(int)worst.OverallLevel!.Value]} por {string.Join(", ", reasons)}.";
    }
}
