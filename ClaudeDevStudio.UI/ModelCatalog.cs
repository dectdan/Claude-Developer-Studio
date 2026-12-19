// ModelCatalog.cs -- the model lists of the five AI providers, for the tray app's "Configure AI Keys"
// window (P13). The same normalization as mcp-server\ai-models.js (which the workbench uses for
// list_models and for pricing): one shape, and prices in dollars per million tokens, whatever unit
// the provider publishes them in (Together: $/M tokens; OpenRouter: $/token as text; DeepInfra: $/M
// tokens under metadata.pricing; Groq and Fireworks publish none).
using System.Globalization;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ClaudeDevStudio.TrayApp
{
    internal sealed record ModelInfo(string Id, long? Context, bool Chat, double? InPerM, double? OutPerM)
    {
        public string PriceText =>
            InPerM is null || OutPerM is null ? "" : $"${Fmt(InPerM.Value)}/${Fmt(OutPerM.Value)} per M tokens";

        public string Describe() =>
            string.Join(", ", new[] { PriceText, Context is long c ? $"context {c:N0}" : "" }.Where(s => s.Length > 0));

        private static string Fmt(double n) => (Math.Round(n * 10000) / 10000).ToString("0.####", CultureInfo.InvariantCulture);
    }

    internal static class ModelCatalog
    {
        public static readonly string[] Providers = { "together", "groq", "deepinfra", "fireworks", "openrouter" };

        public static readonly string[] Modes = { "code", "prose", "json", "fast", "cheap", "broad" };

        public static readonly Dictionary<string, string> ListUrls = new()
        {
            ["together"]   = "https://api.together.xyz/v1/models",
            ["groq"]       = "https://api.groq.com/openai/v1/models",
            ["deepinfra"]  = "https://api.deepinfra.com/v1/openai/models",
            ["fireworks"]  = "https://api.fireworks.ai/inference/v1/models",
            ["openrouter"] = "https://openrouter.ai/api/v1/models",
        };

        /// <summary>GET the provider's model list with the key. ok = the key was accepted (HTTP 2xx).</summary>
        public static async Task<(bool Ok, List<ModelInfo> Models)> LoadAsync(HttpClient http, string providerId, string apiKey)
        {
            var none = new List<ModelInfo>();
            if (string.IsNullOrWhiteSpace(apiKey) || !ListUrls.TryGetValue(providerId, out var url)) return (false, none);
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
                using var response = await http.SendAsync(request);
                if (!response.IsSuccessStatusCode) return (false, none);
                var body = await response.Content.ReadAsStringAsync();
                try { return (true, Parse(providerId, body)); }
                catch (JsonException) { return (true, none); }   // the key works; the list could not be read
            }
            catch { return (false, none); }
        }

        public static List<ModelInfo> Parse(string providerId, string json)
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var arr = root.ValueKind == JsonValueKind.Array ? root
                    : root.TryGetProperty("data", out var d) && d.ValueKind == JsonValueKind.Array ? d
                    : default;
            var list = new List<ModelInfo>();
            if (arr.ValueKind != JsonValueKind.Array) return list;
            foreach (var m in arr.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object) continue;
                var id = Str(m, "id") ?? Str(m, "modelId") ?? Str(m, "model_name");
                if (string.IsNullOrEmpty(id)) continue;
                JsonElement meta = m.TryGetProperty("metadata", out var mm) && mm.ValueKind == JsonValueKind.Object ? mm : default;
                long? context = Num(m, "context_length") ?? Num(m, "context_window") ?? (meta.ValueKind == JsonValueKind.Object ? Num(meta, "context_length") : null);
                double? inM = null, outM = null;
                bool chat = true;
                switch (providerId)
                {
                    case "openrouter":
                        if (m.TryGetProperty("pricing", out var op) && op.ValueKind == JsonValueKind.Object)
                        { inM = Dbl(op, "prompt") * 1e6; outM = Dbl(op, "completion") * 1e6; }
                        if (m.TryGetProperty("architecture", out var ar) && ar.ValueKind == JsonValueKind.Object &&
                            ar.TryGetProperty("output_modalities", out var om) && om.ValueKind == JsonValueKind.Array &&
                            !om.EnumerateArray().Any(x => x.GetString() == "text")) chat = false;
                        break;
                    case "together":
                        if (m.TryGetProperty("pricing", out var tp) && tp.ValueKind == JsonValueKind.Object)
                        { inM = Dbl(tp, "input"); outM = Dbl(tp, "output"); }
                        var type = Str(m, "type");
                        if (type != null && type != "chat" && type != "language" && type != "model") chat = false;
                        break;
                    case "deepinfra":
                        if (meta.ValueKind == JsonValueKind.Object)
                        {
                            if (meta.TryGetProperty("pricing", out var dp) && dp.ValueKind == JsonValueKind.Object)
                            { inM = Dbl(dp, "input_tokens"); outM = Dbl(dp, "output_tokens"); }
                            if (meta.TryGetProperty("tags", out var tags) && tags.ValueKind == JsonValueKind.Array &&
                                !tags.EnumerateArray().Any(t => t.GetString() is "chat" or "text-generation" or "text" or "llm")) chat = false;
                        }
                        break;
                    default:
                        var t2 = Str(m, "type");
                        if (t2 != null && t2 != "chat" && t2 != "language" && t2 != "model") chat = false;
                        break;
                }
                list.Add(new ModelInfo(id, context, chat, inM, outM));
            }
            return list;
        }

        private static string? Str(JsonElement e, string name) =>
            e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

        private static long? Num(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var n)) return n;
            return null;
        }

        private static double? Dbl(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out var v)) return null;
            if (v.ValueKind == JsonValueKind.Number) return v.GetDouble();
            if (v.ValueKind == JsonValueKind.String && double.TryParse(v.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) return d;
            return null;
        }
    }
}
