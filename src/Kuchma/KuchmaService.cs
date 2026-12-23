using Microsoft.Extensions.Hosting;
using Serilog;

namespace Kuchma;

// Only our own operator instructions are safe to include verbatim in the log.
internal sealed class SetupException(string message) : Exception(message);

internal sealed class KuchmaService(Settings settings, string mode, IHostApplicationLifetime lifetime)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await RunAsync(stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { }
        catch (Exception error)
        {
            Log.Fatal("Worker stopped. {Reason}", error is SetupException ? error.Message : error.GetType().Name);
            Environment.ExitCode = 1;
        }
        finally
        {
            lifetime.StopApplication();
        }
    }

    private async Task RunAsync(CancellationToken ct)
    {
        var apiHash = Environment.GetEnvironmentVariable("TELEGRAM_API_HASH");
        if (!int.TryParse(Environment.GetEnvironmentVariable("TELEGRAM_API_ID"), out var apiId)
            || apiId <= 0 || string.IsNullOrWhiteSpace(apiHash))
            throw new SetupException("Set TELEGRAM_API_ID and TELEGRAM_API_HASH before signing in.");

        using var telegram = new TelegramClient(apiId, apiHash,
            Environment.GetEnvironmentVariable("TELEGRAM_PHONE"), "data/kuchma.session", settings.Telegram.DeviceModel);
        await telegram.LoginAsync(ct);
        var chats = await telegram.ResolveAsync(settings.Telegram.Chats, ct);
        Log.Information("Telegram connected. Resolved {ChatCount} chats.", chats.Count);
        if (mode == "--login") return;

        using var store = new Store(settings.Storage.Database);
        var worker = new Worker(settings, store, telegram);
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(settings.Telegram.PollingIntervalSeconds));
        using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
        var ollama = new OllamaClient(http, settings.Ollama);
        Task analysis = Task.CompletedTask;
        var nextCleanup = DateTime.MinValue;
        try
        {
            do
            {
                bool success = await worker.RunOnceAsync(chats, ct);
                if (settings.Ollama.Enabled && analysis.IsCompleted)
                    analysis = AnalyzeAsync(ollama, ct);

                if (DateTime.UtcNow >= nextCleanup)
                {
                    store.RemoveExpired(settings.Storage, DateTime.UtcNow);
                    nextCleanup = DateTime.UtcNow.AddDays(1);
                }
                if (mode == "--once")
                {
                    if (!success) Environment.ExitCode = 1;
                    break;
                }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        finally
        {
            await analysis;
        }
    }

    // Use a separate SQLite connection so a slow vision model never blocks the next poll.
    private async Task AnalyzeAsync(OllamaClient client, CancellationToken ct)
    {
        try
        {
            using var db = new Store(settings.Storage.Database);
            var batch = db.PendingAnalysis(settings);
            await client.ProcessBatchAsync(batch, db.CompleteAnalysis, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception error)
        {
            Log.Error("Ollama analysis deferred ({ErrorType})", error.GetType().Name);
        }
    }
}
