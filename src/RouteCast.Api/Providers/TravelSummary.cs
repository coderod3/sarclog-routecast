using System.Net.Http.Headers;
using System.Text.Json;
using RouteCast.Api.Analysis;
using RouteCast.Domain.Risk;

namespace RouteCast.Api.Providers;

public sealed class TravelSummary(HttpClient http, IConfiguration config)
{
    private static string? GeminiKey(IConfiguration config) =>
        config["Gemini:ApiKey"] ?? config["GEMINI_API_KEY"];

    public static bool Enabled(IConfiguration config) =>
        !string.IsNullOrWhiteSpace(GeminiKey(config)) ||
        !string.IsNullOrWhiteSpace(config["OpenAI:ApiKey"]);

    public async Task<string?> DescribeAsync(OptionMetrics option, bool blocked, bool feasible, decimal? index, CancellationToken ct)
    {
        var facts = new List<string> { $"A jornada inclui {option.Stops} parada(s)." };
        var tips = new List<string> { "Confira a previsão novamente perto da partida." };
        if (option.RoadPercent < 100)
        {
            facts.Add("A cobertura viária é incompleta.");
            tips.Add("Verifique o pavimento antes de comparar o risco das rotas.");
        }
        if (option.CoveredTicks < option.DrivingTicks)
        {
            facts.Add("Há lacunas na previsão essencial.");
            tips.Add("Consulte os trechos sem previsão antes de decidir.");
        }
        if (option.Warning is { } warning && warning != OfficialWeatherWarning.None)
        {
            string[] colors = ["", "amarelo", "laranja", "vermelho"];
            facts.Add($"O INMET publicou aviso {colors[(int)warning]} aplicável à viagem.");
            tips.Add("Consulte a vigência e a área do aviso antes de sair.");
        }
        if (option.MeteorologicalPeak is { } peak)
        {
            string[] levels = ["baixo", "moderado", "alto", "crítico"];
            facts.Add($"O pico meteorológico observado é {levels[(int)peak]}.");
            tips.Add("Confira os fatores de risco no horário de passagem de cada trecho.");
        }
        var heading = blocked ? "Rota bloqueada." : !feasible ? "Horário inviável." :
            index is decimal ir ? $"IR calculado em {ir:F2}." : "Dados insuficientes para comparar o IR.";
        var extract = await Generate(facts.ToArray(), tips.ToArray(), ct);
        return extract == null ? null : heading + " " + extract;
    }

    public async Task<string?> Generate(string[] facts, string[] tips, CancellationToken ct)
    {
        if (!Enabled(config)) return null;
        try
        {
            var gemini = GeminiKey(config);
            var google = !string.IsNullOrWhiteSpace(gemini);
            var model = config["Gemini:Model"] ?? "gemini-3.1-flash-lite";
            if (google && !System.Text.RegularExpressions.Regex.IsMatch(model, @"\Agemini-[a-z0-9.-]+\z")) return null;
            using var request = new HttpRequestMessage(HttpMethod.Post, google ?
                $"https://generativelanguage.googleapis.com/v1beta/models/{model}:generateContent" :
                "https://api.openai.com/v1/responses");
            var schema = new
            {
                type = "object",
                additionalProperties = false,
                required = new[] { "fact", "tip" },
                properties = new
                {
                    fact = new { type = "string", @enum = facts },
                    tip = new { type = "string", @enum = tips }
                }
            };
            if (google)
            {
                request.Headers.Add("x-goog-api-key", gemini!);
                var prompt = "Escolha um fato prioritário e uma dica coerente. Priorize avisos, riscos e lacunas. " +
                    JsonSerializer.Serialize(new { facts, tips });
                request.Content = JsonContent.Create(new
                {
                    contents = new[] { new { role = "user", parts = new[] { new { text = prompt } } } },
                    generationConfig = new { responseMimeType = "application/json", responseJsonSchema = schema }
                });
            }
            else
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", config["OpenAI:ApiKey"]);
                request.Content = JsonContent.Create(new
                {
                    model = config["OpenAI:Model"] ?? "gpt-5-mini",
                    store = false,
                    max_output_tokens = 512,
                    reasoning = new { effort = "minimal" },
                    instructions = "Resuma a viagem escolhendo um fato prioritário e uma dica coerente. Priorize lacunas e riscos.",
                    input = JsonSerializer.Serialize(new { facts, tips }),
                    text = new { format = new { type = "json_schema", name = "route_summary", strict = true, schema } }
                });
            }
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = await JsonDocument.ParseAsync(await response.Content.ReadAsStreamAsync(ct), cancellationToken: ct);
            JsonElement output;
            if (google)
            {
                var candidate = doc.RootElement.GetProperty("candidates").EnumerateArray().Single();
                if (candidate.GetProperty("finishReason").GetString() != "STOP") return null;
                output = candidate.GetProperty("content").GetProperty("parts").EnumerateArray()
                    .Single(part => !part.TryGetProperty("thought", out var thought) || thought.ValueKind != JsonValueKind.True);
            }
            else
            {
                if (doc.RootElement.GetProperty("status").GetString() != "completed") return null;
                output = doc.RootElement.GetProperty("output").EnumerateArray()
                    .Where(x => x.GetProperty("type").GetString() == "message")
                    .SelectMany(x => x.GetProperty("content").EnumerateArray()).Single();
                if (output.GetProperty("type").GetString() != "output_text") return null;
            }
            using var json = JsonDocument.Parse(output.GetProperty("text").GetString()!);
            if (json.RootElement.EnumerateObject().Count() != 2) return null;
            var fact = json.RootElement.GetProperty("fact").GetString();
            var tip = json.RootElement.GetProperty("tip").GetString();
            return facts.Contains(fact) && tips.Contains(tip) ? fact + " " + tip : null;
        }
        catch (Exception e) when (e is JsonException or IOException or HttpRequestException or InvalidOperationException
            or KeyNotFoundException or ArgumentException or FormatException || e is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
