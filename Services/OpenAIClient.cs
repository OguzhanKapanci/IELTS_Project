using System.Net;
using System.Text;
using System.Text.Json;
using IELTS_Project.Models;

namespace IELTS_Project.Services
{
    // OpenAI ile konuşan tek yer. API anahtarı: dotnet user-secrets -> "OpenAI:ApiKey" (asla tarayıcıya gitmez).
    // - CreateStructuredAsync: Responses API, JSON şemasına uyan cevap (Writing ve Speaking puanlaması)
    // - CreateRealtimeSecretAsync: tarayıcının canlı ses oturumu açabilmesi için kısa ömürlü geçici anahtar
    // Her istek önce günlük harcama sınırından geçer (AiBudget); sınır doluysa AiBudgetException.
    public class OpenAIClient
    {
        private readonly HttpClient _http;
        private readonly IConfiguration _config;
        private readonly AiBudget _budget;
        private readonly ILogger<OpenAIClient> _logger;

        public OpenAIClient(HttpClient http, IConfiguration config, AiBudget budget, ILogger<OpenAIClient> logger)
        {
            _budget = budget;
            _http = http;
            _config = config;
            _logger = logger;
        }

        private string ApiKey
        {
            get
            {
                var key = _config["OpenAI:ApiKey"];
                if (string.IsNullOrWhiteSpace(key))
                    throw new GradingException("OpenAI API anahtarı bulunamadı. 'dotnet user-secrets set \"OpenAI:ApiKey\" ...' ile ekleyin.", retryable: false);
                return key;
            }
        }

        // ---------- Responses API ----------
        public async Task<string> CreateStructuredAsync(AiUsageKind kind, string developer, string user, string schemaName, object schema, CancellationToken ct,
            string? reasoningEffort = null)
        {
            var body = new Dictionary<string, object?>
            {
                ["model"] = _config["OpenAI:Model"] ?? "gpt-6.2-sol",
                ["reasoning"] = new Dictionary<string, object> { ["effort"] = reasoningEffort ?? _config["OpenAI:ReasoningEffort"] ?? "medium" },
                ["max_output_tokens"] = 16000,
                ["input"] = new object[]
                {
                    new Dictionary<string, string> { ["role"] = "developer", ["content"] = developer },
                    new Dictionary<string, string> { ["role"] = "user", ["content"] = user }
                },
                ["text"] = new Dictionary<string, object>
                {
                    ["format"] = new Dictionary<string, object>
                    {
                        ["type"] = "json_schema",
                        ["name"] = schemaName,
                        ["strict"] = true,
                        ["schema"] = schema
                    }
                }
            };

            var json = await PostPaidAsync(kind, "v1/responses", body, ct);
            LogUsage(schemaName, json);
            return ReadOutputText(json);
        }

        // Her değerlendirmenin token kullanımı loga yazılır (maliyeti ölçmek için)
        private void LogUsage(string schemaName, string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("usage", out var u)) return;
                static int Get(JsonElement e, string a, string? b = null)
                {
                    if (!e.TryGetProperty(a, out var v)) return 0;
                    if (b == null) return v.ValueKind == JsonValueKind.Number ? v.GetInt32() : 0;
                    return v.ValueKind == JsonValueKind.Object && v.TryGetProperty(b, out var w) && w.ValueKind == JsonValueKind.Number ? w.GetInt32() : 0;
                }
                _logger.LogInformation("OpenAI kullanımı ({Schema}): girdi {Input} (önbellekten {Cached}), çıktı {Output} (düşünme {Reasoning})",
                    schemaName, Get(u, "input_tokens"), Get(u, "input_tokens_details", "cached_tokens"),
                    Get(u, "output_tokens"), Get(u, "output_tokens_details", "reasoning_tokens"));
            }
            catch (JsonException) { }
        }

        // Ham /v1/responses yanıtında metin: output[] -> type "message" -> content[] -> type "output_text" -> text
        private static string ReadOutputText(string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var status = root.TryGetProperty("status", out var s) ? s.GetString() : null;
            if (status != "completed")
            {
                var reason = root.TryGetProperty("incomplete_details", out var d) && d.ValueKind == JsonValueKind.Object
                             && d.TryGetProperty("reason", out var r) ? r.GetString() : status;
                throw new GradingException($"Değerlendirme tamamlanamadı ({reason}).", retryable: reason == "max_output_tokens");
            }

            var text = new StringBuilder();
            foreach (var item in root.GetProperty("output").EnumerateArray())
            {
                if (item.GetProperty("type").GetString() != "message") continue;

                foreach (var part in item.GetProperty("content").EnumerateArray())
                {
                    var type = part.GetProperty("type").GetString();
                    if (type == "refusal")
                        throw new GradingException("Model bu metni değerlendirmeyi reddetti.", retryable: false);
                    if (type == "output_text")
                        text.Append(part.GetProperty("text").GetString());
                }
            }

            if (text.Length == 0)
                throw new GradingException("Modelden boş yanıt geldi.", retryable: true);

            return text.ToString();
        }

        // ---------- Realtime: geçici anahtar ----------
        public async Task<RealtimeSecret> CreateRealtimeSecretAsync(object session, int expiresInSeconds, bool reconnect, CancellationToken ct)
        {
            var body = new Dictionary<string, object>
            {
                ["expires_after"] = new Dictionary<string, object> { ["anchor"] = "created_at", ["seconds"] = expiresInSeconds },
                ["session"] = session
            };

            // Başlamış sınav bağlantı kopunca yarıda kalmasın: yeniden bağlanma sınıra takılmaz ama harcamaya yazılır
            var json = await PostPaidAsync(AiUsageKind.SpeakingSession, "v1/realtime/client_secrets", body, ct, force: reconnect);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            return new RealtimeSecret(
                root.GetProperty("value").GetString()!,
                root.TryGetProperty("expires_at", out var e) ? e.GetInt64() : 0);
        }

        // ---------- Ortak HTTP ----------
        private async Task<string> PostPaidAsync(AiUsageKind kind, string path, object body, CancellationToken ct, bool force = false)
        {
            var reservation = await _budget.ReserveAsync(kind, force, ct);
            try
            {
                return await PostJsonAsync(path, body, ct);
            }
            catch (GradingException ex) when (!ex.MayBeCharged)
            {
                await _budget.ReleaseAsync(reservation);
                throw;
            }
        }

        private async Task<string> PostJsonAsync(string path, object body, CancellationToken ct)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path)
            {
                Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new("Bearer", ApiKey);

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(request, ct);
            }
            catch (HttpRequestException ex)
            {
                throw new GradingException("OpenAI'ye bağlanılamadı: " + ex.Message, retryable: true);
            }
            catch (TaskCanceledException) when (!ct.IsCancellationRequested)
            {
                throw new GradingException("OpenAI zamanında yanıt vermedi.", retryable: true) { MayBeCharged = true };
            }

            using (response)
            {
                var json = await response.Content.ReadAsStringAsync(ct);
                if (!response.IsSuccessStatusCode)
                {
                    var status = (int)response.StatusCode;
                    var retryable = response.StatusCode == HttpStatusCode.TooManyRequests || status >= 500;
                    // 429 iki anlama gelir: çok sık istek (beklemek çözer) ya da hesapta bakiye bitti (beklemek çözmez)
                    var rateLimited = response.StatusCode == HttpStatusCode.TooManyRequests && !json.Contains("insufficient_quota");
                    throw new GradingException($"OpenAI hata döndürdü ({status}): {ErrorMessage(json)}", retryable) { RateLimited = rateLimited };
                }
                return json;
            }
        }

        private static string ErrorMessage(string json)
        {
            try
            {
                using var doc = JsonDocument.Parse(json);
                if (doc.RootElement.TryGetProperty("error", out var e) && e.TryGetProperty("message", out var m))
                    return m.GetString() ?? "bilinmeyen hata";
            }
            catch (JsonException) { }
            return json.Length > 200 ? json[..200] : json;
        }
    }

    public record RealtimeSecret(string Value, long ExpiresAt);

    // OpenAI çağrısı başarısız olduğunda. Retryable: kısa bir beklemeden sonra tekrar denemeye değer mi?
    public class GradingException : Exception
    {
        public bool Retryable { get; }
        public bool MayBeCharged { get; init; }   // istek yanıtsız kaldı ama OpenAI işlemiş (ve ücretlendirmiş) olabilir

        public bool RateLimited { get; init; }    // OpenAI "dakikadaki istek sınırı aşıldı" dedi

        public GradingException(string message, bool retryable) : base(message)
        {
            Retryable = retryable;
        }
    }
}
