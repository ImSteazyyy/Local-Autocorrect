using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Autocorrect.Core;

public sealed record RewriteResponse(
    bool Success,
    string RewrittenText,
    string DetectedLanguage,
    string? ErrorMessage,
    long FirstTokenMs,
    long TotalMs);

public sealed class LocalRewriteService
{
    private static readonly HttpClient SharedHttp = new(new HttpClientHandler
    {
        UseProxy = false,
        AllowAutoRedirect = false
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    private readonly AutocorrectEngine _engine;

    public LocalRewriteService(AutocorrectEngine engine)
    {
        _engine = engine;
    }

    public static bool IsLoopbackEndpoint(string? endpoint)
    {
        if (!Uri.TryCreate(endpoint?.Trim(), UriKind.Absolute, out var uri))
            return false;

        if (uri.Scheme is not ("http" or "https"))
            return false;

        return uri.IsLoopback;
    }

    public string DetectTextLanguage(string text, LanguageMode mode)
    {
        if (mode == LanguageMode.ItalianOnly) return "it";
        if (mode == LanguageMode.EnglishOnly) return "en";
        if (mode == LanguageMode.FrenchOnly) return "fr";
        if (mode == LanguageMode.SpanishOnly) return "es";

        var tokens = text.Split([' ', '\r', '\n', '\t', ',', '.', ';', ':', '!', '?', '"', '\'', '(', ')'],
            StringSplitOptions.RemoveEmptyEntries);

        int itScore = 0;
        int enScore = 0;
        foreach (var raw in tokens)
        {
            var w = raw.Trim().ToLowerInvariant();
            if (w.Length < 2) continue;

            // Pesi rapidi su dizionari già in memoria
            var itRes = _engine.EvaluateLanguagePresence(w);
            if (itRes == "it") itScore += 2;
            else if (itRes == "en") enScore += 2;
        }

        return enScore > itScore ? "en" : "it";
    }

    public static string BuildPrompt(
        string text,
        RewriteMode mode,
        string langCode,
        IReadOnlyCollection<string> protectedWords)
    {
        string langName = langCode switch
        {
            "en" => "English",
            "fr" => "French",
            "es" => "Spanish",
            _ => "Italian"
        };
        string task = mode switch
        {
            RewriteMode.FixGrammar => $"Fix grammar, spelling and punctuation in {langName} while keeping the original meaning and tone.",
            RewriteMode.Clearer => $"Rewrite in {langName} to make it clearer, smoother and easier to read while keeping the original meaning.",
            RewriteMode.MoreFormal => $"Rewrite in {langName} using a more formal and professional tone while keeping the original meaning.",
            RewriteMode.MoreInformal => $"Rewrite in {langName} using a more informal, friendly and natural tone while keeping the original meaning.",
            _ => $"Fix grammar and spelling in {langName}."
        };

        string protectedList = protectedWords.Count > 0
            ? string.Join(", ", protectedWords.Take(40))
            : "none";

        return $"""
            {task}
            Rules:
            - Output ONLY the rewritten text, with no explanations, no quotes, and no markdown wrappers.
            - Keep the output strictly in {langName}.
            - Preserve exact spelling and casing of proper nouns, technical terms, URLs, @mentions, emojis, markdown syntax, code snippets/backticks, and these protected words: {protectedList}.

            Text:
            {text}
            """;
    }

    public async Task<(bool Available, List<string> Models, string? Error)> CheckAvailabilityAsync(
        string endpoint,
        CancellationToken ct = default)
    {
        if (!IsLoopbackEndpoint(endpoint))
            return (false, [], "Endpoint rifiutato: è consentito solo un indirizzo locale (127.0.0.1 o localhost).");

        try
        {
            var baseUri = endpoint.TrimEnd('/');
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(3));

            using var resp = await SharedHttp.GetAsync($"{baseUri}/api/tags", cts.Token);
            if (!resp.IsSuccessStatusCode)
                return (false, [], $"Ollama locale ha risposto con stato {(int)resp.StatusCode}.");

            var json = await resp.Content.ReadAsStringAsync(cts.Token);
            using var doc = JsonDocument.Parse(json);
            var models = new List<string>();
            if (doc.RootElement.TryGetProperty("models", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in arr.EnumerateArray())
                {
                    if (item.TryGetProperty("name", out var nameEl))
                    {
                        var name = nameEl.GetString();
                        if (!string.IsNullOrWhiteSpace(name))
                            models.Add(name);
                    }
                }
            }
            return (true, models, null);
        }
        catch (OperationCanceledException)
        {
            return (false, [], "Ollama locale non risponde su 127.0.0.1 (timeout). Avvia Ollama per usare la riscrittura.");
        }
        catch (Exception ex)
        {
            return (false, [], $"Ollama locale non disponibile: {ex.Message}");
        }
    }

    public async Task<RewriteResponse> RewriteAsync(
        string text,
        RewriteMode mode,
        AppConfig config,
        CancellationToken ct = default,
        IProgress<string>? streamProgress = null)
    {
        if (string.IsNullOrWhiteSpace(text))
            return new RewriteResponse(false, text, "it", "Nessun testo selezionato.", 0, 0);

        if (!IsLoopbackEndpoint(config.RewriteEndpoint))
            return new RewriteResponse(false, text, "it", "Endpoint non valido: è consentito solo 127.0.0.1 / localhost.", 0, 0);

        string lang = DetectTextLanguage(text, config.LanguageMode);
        string prompt = BuildPrompt(text, mode, lang, config.PersonalIgnoreWords);
        string baseUri = config.RewriteEndpoint.TrimEnd('/');

        var sw = Stopwatch.StartNew();
        long firstTokenMs = 0;

        try
        {
            var payload = new
            {
                model = config.RewriteModel,
                prompt,
                stream = true,
                keep_alive = "2m",
                options = new
                {
                    temperature = 0.2
                }
            };

            using var req = new HttpRequestMessage(HttpMethod.Post, $"{baseUri}/api/generate")
            {
                Content = JsonContent.Create(payload)
            };

            using var resp = await SharedHttp.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!resp.IsSuccessStatusCode)
            {
                string errBody = await resp.Content.ReadAsStringAsync(ct);
                if ((int)resp.StatusCode == 404 || errBody.Contains("not found", StringComparison.OrdinalIgnoreCase))
                {
                    return new RewriteResponse(
                        false,
                        text,
                        lang,
                        $"Modello '{config.RewriteModel}' non installato in Ollama. Scaricalo manualmente con: ollama pull {config.RewriteModel}",
                        0,
                        sw.ElapsedMilliseconds);
                }

                return new RewriteResponse(false, text, lang, $"Errore Ollama ({(int)resp.StatusCode}): {errBody}", 0, sw.ElapsedMilliseconds);
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream, Encoding.UTF8);
            var sb = new StringBuilder();

            while (await reader.ReadLineAsync(ct) is { } line)
            {
                ct.ThrowIfCancellationRequested();
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                using var doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("response", out var tokenEl))
                {
                    var piece = tokenEl.GetString();
                    if (!string.IsNullOrEmpty(piece))
                    {
                        if (firstTokenMs == 0)
                            firstTokenMs = sw.ElapsedMilliseconds;
                        sb.Append(piece);
                        streamProgress?.Report(sb.ToString());
                    }
                }

                if (doc.RootElement.TryGetProperty("done", out var doneEl) && doneEl.ValueKind == JsonValueKind.True)
                    break;
            }

            sw.Stop();
            var output = sb.ToString().Trim();
            if (string.IsNullOrWhiteSpace(output))
                return new RewriteResponse(false, text, lang, "Il modello locale ha restituito una risposta vuota.", firstTokenMs, sw.ElapsedMilliseconds);

            return new RewriteResponse(true, output, lang, null, firstTokenMs, sw.ElapsedMilliseconds);
        }
        catch (OperationCanceledException)
        {
            return new RewriteResponse(false, text, lang, "Richiesta annullata o timeout superato.", firstTokenMs, sw.ElapsedMilliseconds);
        }
        catch (HttpRequestException)
        {
            return new RewriteResponse(
                false,
                text,
                lang,
                $"Ollama locale non raggiungibile su {config.RewriteEndpoint}. Avvia Ollama per usare la riscrittura.",
                firstTokenMs,
                sw.ElapsedMilliseconds);
        }
    }
}
