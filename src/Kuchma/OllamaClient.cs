using System.Diagnostics;
using System.Net.Http.Json;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Serilog;
using Serilog.Events;
using SkiaSharp;

namespace Kuchma;

internal record AnalysisItem(long Id, long ChatId, string Path, byte[] Sha256, long Failures = 0,
    bool IsVideo = false, bool AfterRepetition = false);
internal record ImageDescription(
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("extracted_text")] string ExtractedText);

internal sealed class OllamaClient(HttpClient http, OllamaSettings settings)
{
    private readonly string api = settings.Endpoint.TrimEnd('/') + "/api/";
    // Keep non-ASCII text readable while escaping quotes, line breaks and terminal controls.
    private static readonly JsonSerializerOptions LogJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public async Task ProcessBatchAsync(IReadOnlyList<AnalysisItem> items,
        Action<AnalysisItem, ImageDescription> save, Action<AnalysisItem, string, int> fail,
        CancellationToken cancellationToken)
    {
        if (!settings.Enabled || items.Count == 0) return;

        cancellationToken.ThrowIfCancellationRequested();
        var batch = Stopwatch.StartNew();
        int saved = 0, failed = 0;
        try
        {
            if (!await SetModelAsync(unload: false, cancellationToken)) return;
            foreach (var item in items)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var analysis = Stopwatch.StartNew();
                var diagnostics = new Diagnostics();
                ImageDescription description;
                try
                {
                    description = await DescribeAsync(item, diagnostics, cancellationToken);
                }
                catch (Exception error) when (error is HttpRequestException or OperationCanceledException
                    or JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var details = diagnostics.DescribeFailure(error, settings.MaxTokens);
                    fail(item, details, settings.MaxRetries);
                    // Keep private model output out of SQLite's analysis_last_error.
                    if (settings.LogFailedResponses && diagnostics.FailedJson is { } json)
                        details += ResponseLog("failedJson", json);
                    bool exhausted = item.Failures >= settings.MaxRetries;
                    if (exhausted) failed++;
                    Log.Write(exhausted ? LogEventLevel.Error : LogEventLevel.Warning,
                        "Ollama analysis {Status:l} for image={ImageId} attempt={Attempt}/{MaxAttempts} elapsed={ElapsedMs} ms {Details:l}",
                        exhausted ? "failed" : "pending", item.Id, item.Failures + 1, settings.MaxRetries + 1L,
                        analysis.ElapsedMilliseconds, details);
                    continue;
                }
                save(item, description);
                saved++;
                var level = settings.LogSuccessfulResponses || item.Failures > 0 ? LogEventLevel.Information : LogEventLevel.Debug;
                if (!Log.IsEnabled(level)) continue;
                // Log only after the save succeeds.
                var response = settings.LogSuccessfulResponses && diagnostics.Reply?.Message?.Content is { } content
                    ? diagnostics.ResponseDetails(settings.MaxTokens) + ResponseLog("successfulJson", content)
                    : "";
                Log.Write(level, "Ollama analysis saved for image={ImageId} attempt={Attempt} elapsed={ElapsedMs} ms{Details:l}",
                    item.Id, item.Failures + 1, analysis.ElapsedMilliseconds, response);
            }
        }
        finally
        {
            // A cancelled batch still needs to release the model.
            if (settings.UnloadAfterProcessing)
                await SetModelAsync(unload: true, CancellationToken.None);
            Log.Information("Ollama batch ended saved={Saved} pending={Pending} failed={Failed} elapsed={ElapsedMs} ms",
                saved, items.Count - saved - failed, failed, batch.ElapsedMilliseconds);
        }
    }

    private static string ResponseLog(string field, string content)
    {
        var preview = OllamaText.CollapseLabels(content);
        if (preview != content) field += "Preview";
        return $" {field}={JsonSerializer.Serialize(preview, LogJson)}";
    }

    private async Task<bool> SetModelAsync(bool unload, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(unload ? TimeSpan.FromSeconds(10) : TimeSpan.FromMinutes(2));
        string action = unload ? "unload" : "load";
        var request = Stopwatch.StartNew();
        Log.Information("Ollama {Action:l} requested model={Model}", action, settings.Model);
        try
        {
            using var response = await http.PostAsJsonAsync(api + "generate", new
            {
                model = settings.Model,
                stream = false,
                keep_alive = unload ? (object)0 : settings.KeepAlive,
                options = new { num_ctx = settings.ContextLength }
            }, timeout.Token);
            response.EnsureSuccessStatusCode();
            Log.Information("Ollama {Action:l} request succeeded in {ElapsedMs} ms", action, request.ElapsedMilliseconds);
            return true;
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Log.Warning("Ollama {Action:l} request failed after {ElapsedMs} ms ({Reason:l})",
                action, request.ElapsedMilliseconds, FailureReason(error));
            return false;
        }
    }

    private static string FailureReason(Exception error) =>
        error is HttpRequestException { StatusCode: { } code } ? $"HTTP {(int)code}" : error.GetType().Name;

    private sealed record ChatResponse(ChatMessage? Message,
        [property: JsonPropertyName("done_reason")] string? DoneReason,
        [property: JsonPropertyName("eval_count")] long? Tokens,
        [property: JsonPropertyName("prompt_eval_count")] long? PromptTokens);
    private sealed record ChatMessage(string? Content);

    private sealed class Diagnostics
    {
        public string Stage = "image";
        public int? HttpStatus;
        public string? ResponseJson;
        public ChatResponse? Reply;
        public string? Issue;
        public string? FailedJson => Stage == "response-json" ? ResponseJson : Reply?.Message?.Content;

        public string DescribeFailure(Exception error, int maxTokens)
        {
            // Exception messages, JSON paths and model output can all contain private chat content.
            var details = $"stage={Stage} reason={FailureReason(error)}";
            if (HttpStatus.HasValue) details += $" http={HttpStatus}";
            if (error is JsonException json)
                details += $" jsonLine={json.LineNumber} jsonByte={json.BytePositionInLine}";
            if (Issue != null) details += $" issue={Issue}";
            return details + ResponseDetails(maxTokens);
        }

        public string ResponseDetails(int maxTokens)
        {
            var details = ResponseJson == null ? "" : $" responseBytes={Encoding.UTF8.GetByteCount(ResponseJson)}";
            if (Reply != null)
            {
                var reason = Reply.DoneReason switch
                {
                    "stop" or "length" => Reply.DoneReason,
                    null => "unknown",
                    _ => "other"
                };
                var content = Reply.Message?.Content ?? "";
                details += $" doneReason={reason} tokens={Reply.Tokens?.ToString() ?? "unknown"}" +
                    $" maxTokens={maxTokens} contentChars={content.Length} contentBytes={Encoding.UTF8.GetByteCount(content)}";
                if (Reply.PromptTokens.HasValue) details += $" promptTokens={Reply.PromptTokens.Value}";
            }
            return details;
        }
    }

    private async Task<ImageDescription> DescribeAsync(AnalysisItem item, Diagnostics diagnostics, CancellationToken cancellationToken)
    {
        var message = new
        {
            role = "user",
            content = OllamaText.Prompt(item.IsVideo, item.AfterRepetition),
            images = new[] { PrepareImage(item.Path) }
        };
        diagnostics.Stage = "request";
        using var response = await http.PostAsJsonAsync(api + "chat", new
        {
            model = settings.Model,
            stream = false,
            keep_alive = settings.KeepAlive,
            messages = new[] { message },
            options = new
            {
                num_ctx = settings.ContextLength, num_predict = settings.MaxTokens,
                temperature = settings.Temperature, repeat_penalty = settings.RepeatPenalty
            },
            format = new
            {
                type = "object",
                properties = new { description = new { type = "string" }, extracted_text = new { type = "string" } },
                required = new[] { "description", "extracted_text" },
                additionalProperties = false
            }
        }, cancellationToken);
        diagnostics.HttpStatus = (int)response.StatusCode;
        response.EnsureSuccessStatusCode();
        diagnostics.Stage = "response-json";
        diagnostics.ResponseJson = await response.Content.ReadAsStringAsync(cancellationToken);
        diagnostics.Reply = JsonSerializer.Deserialize<ChatResponse>(diagnostics.ResponseJson, JsonSerializerOptions.Web);
        var content = diagnostics.Reply?.Message?.Content;
        if (string.IsNullOrWhiteSpace(content))
        {
            diagnostics.Issue = "missing-content";
            throw new InvalidDataException();
        }
        diagnostics.Stage = "model-json";
        ImageDescription? result;
        try
        {
            result = JsonSerializer.Deserialize<ImageDescription>(content);
        }
        catch (JsonException)
        {
            // A loop can exhaust the token budget before the model closes the JSON string.
            if (OllamaText.HasLoop(content)) diagnostics.Issue = OllamaText.RepetitionIssue;
            throw;
        }
        diagnostics.Stage = "validation";
        if (string.IsNullOrWhiteSpace(result?.Description) || result.ExtractedText is null)
        {
            diagnostics.Issue = string.IsNullOrWhiteSpace(result?.Description) ? "missing-description" : "missing-extracted-text";
            throw new InvalidDataException();
        }
        // Remove repeated labels before looking for loops inside a line, but check the
        // entire remaining answer before applying the storage limit.
        var text = OllamaText.DeduplicateText(result.ExtractedText);
        if (OllamaText.HasLoop(result.Description) || OllamaText.HasLoop(text))
        {
            diagnostics.Issue = OllamaText.RepetitionIssue;
            throw new InvalidDataException();
        }
        return result with { ExtractedText = OllamaText.LimitLength(text) };
    }

    private byte[] PrepareImage(string path)
    {
        using var bitmap = SKBitmap.Decode(path) ?? throw new InvalidDataException();
        int longest = Math.Max(bitmap.Width, bitmap.Height);
        double scale = Math.Min(1, (double)settings.MaxImageDimension / longest);
        var size = new SKSizeI(Math.Max(1, (int)Math.Round(bitmap.Width * scale)),
            Math.Max(1, (int)Math.Round(bitmap.Height * scale)));
        using var resized = scale < 1
            ? bitmap.Resize(size, new SKSamplingOptions(SKFilterMode.Linear)) ?? throw new InvalidDataException()
            : null;
        using var png = (resized ?? bitmap).Encode(SKEncodedImageFormat.Png, 100) ?? throw new InvalidDataException();
        return png.ToArray();
    }
}
