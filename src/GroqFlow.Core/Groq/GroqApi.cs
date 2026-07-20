using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace GroqFlow.Core.Groq;

public static class GroqModels
{
    public const string Stt = "whisper-large-v3-turbo";
    public const string Formatter = "llama-3.3-70b-versatile";
}

public interface IGroqApi
{
    Task<string> TranscribeAsync(byte[] wav, string? language, string? prompt, CancellationToken ct = default);
    Task<string> ChatAsync(string system, string user, string model, double temperature, bool jsonMode, CancellationToken ct = default);
    Task<bool> ValidateKeyAsync(CancellationToken ct = default);
}

public sealed class GroqHttpException : Exception
{
    public int StatusCode { get; }
    public GroqHttpException(int statusCode, string? body)
        : base($"Groq API returned HTTP {statusCode}: {Truncate(body)}")
    {
        StatusCode = statusCode;
    }

    private static string Truncate(string? body) =>
        string.IsNullOrEmpty(body) ? "(no body)" : body.Length <= 300 ? body : body[..300];
}

// Groq HTTP client. Two endpoints: Whisper transcription (multipart) and
// chat completions (JSON). 30 s per-request timeout, one retry on 5xx / transport error.
public sealed class GroqApi : IGroqApi
{
    private const string BaseUrl = "https://api.groq.com/openai/v1";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(30),
    };

    private readonly string _apiKey;

    public GroqApi(string apiKey)
    {
        _apiKey = apiKey;
    }

    // MARK: Transcription

    public async Task<string> TranscribeAsync(byte[] wav, string? language, string? prompt, CancellationToken ct = default)
    {
        var data = await PerformAsync(() =>
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent(GroqModels.Stt), "model" },
                { new StringContent("json"), "response_format" },
                { new StringContent("0"), "temperature" },
            };
            if (!string.IsNullOrEmpty(language))
                form.Add(new StringContent(language), "language");
            if (!string.IsNullOrEmpty(prompt))
                form.Add(new StringContent(prompt), "prompt");

            var file = new ByteArrayContent(wav);
            file.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(file, "file", "audio.wav");

            return NewRequest(HttpMethod.Post, "audio/transcriptions", form);
        }, ct);

        return ParseTranscription(data);
    }

    // Groq Whisper intermittently returns HTTP 200 with an empty transcript for
    // valid speech — non-deterministic and server-side; a plain retry recovers
    // effectively all of them. Try once with the prompt, then once bare
    // (no prompt/language) if the first is empty or throws. Returns the trimmed
    // transcript ("" if still empty); rethrows only if the bare attempt also errors.
    public async Task<string> TranscribeRetryingAsync(byte[] wav, string? language, string? prompt, CancellationToken ct = default)
    {
        try
        {
            var first = (await TranscribeAsync(wav, language, prompt, ct)).Trim();
            if (first.Length > 0) return first;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            // fall through to the bare retry
        }
        return (await TranscribeAsync(wav, language: null, prompt: null, ct)).Trim();
    }

    // MARK: Chat

    public async Task<string> ChatAsync(string system, string user, string model, double temperature, bool jsonMode, CancellationToken ct = default)
    {
        var payload = new Dictionary<string, object?>
        {
            ["model"] = model,
            ["temperature"] = temperature,
            ["messages"] = new[]
            {
                new Dictionary<string, string> { ["role"] = "system", ["content"] = system },
                new Dictionary<string, string> { ["role"] = "user", ["content"] = user },
            },
        };
        if (jsonMode)
            payload["response_format"] = new Dictionary<string, string> { ["type"] = "json_object" };

        var json = JsonSerializer.Serialize(payload);

        var data = await PerformAsync(
            () => NewRequest(HttpMethod.Post, "chat/completions",
                             new StringContent(json, Encoding.UTF8, "application/json")),
            ct);

        return ParseChatContent(data);
    }

    // MARK: Key validation

    public async Task<bool> ValidateKeyAsync(CancellationToken ct = default)
    {
        try
        {
            using var response = await Http.SendAsync(NewRequest(HttpMethod.Get, "models", content: null), ct);
            return response.StatusCode == System.Net.HttpStatusCode.OK;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            return false;
        }
    }

    // MARK: Transport

    private HttpRequestMessage NewRequest(HttpMethod method, string path, HttpContent? content)
    {
        var request = new HttpRequestMessage(method, $"{BaseUrl}/{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
        if (content != null) request.Content = content;
        return request;
    }

    // One request with a single retry on 5xx or transport error. Requests are not
    // reusable after sending, so the caller passes a factory.
    private static async Task<string> PerformAsync(Func<HttpRequestMessage> makeRequest, CancellationToken ct)
    {
        var attempt = 0;
        while (true)
        {
            try
            {
                using var response = await Http.SendAsync(makeRequest(), ct);
                var body = await response.Content.ReadAsStringAsync(ct);
                if (response.StatusCode == System.Net.HttpStatusCode.OK)
                    return body;
                if ((int)response.StatusCode is >= 500 and <= 599 && attempt == 0)
                {
                    attempt++;
                    continue;
                }
                throw new GroqHttpException((int)response.StatusCode, body);
            }
            catch (GroqHttpException)
            {
                throw;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch
            {
                // Transport error (timeout, connection loss): retry once.
                if (attempt == 0)
                {
                    attempt++;
                    continue;
                }
                throw;
            }
        }
    }

    // MARK: Response parsing

    public static string ParseTranscription(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                doc.RootElement.TryGetProperty("text", out var text) &&
                text.ValueKind == JsonValueKind.String)
                return text.GetString()!;
        }
        catch (JsonException) { }
        throw new FormatException("Unexpected transcription response shape.");
    }

    public static string ParseChatContent(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            if (doc.RootElement.TryGetProperty("choices", out var choices) &&
                choices.ValueKind == JsonValueKind.Array &&
                choices.GetArrayLength() > 0 &&
                choices[0].TryGetProperty("message", out var message) &&
                message.TryGetProperty("content", out var content) &&
                content.ValueKind == JsonValueKind.String)
                return content.GetString()!;
        }
        catch (JsonException) { }
        throw new FormatException("Unexpected chat response shape.");
    }
}
