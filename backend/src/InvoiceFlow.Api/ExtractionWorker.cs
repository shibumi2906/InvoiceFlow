using InvoiceFlow.Application.Extraction;

namespace InvoiceFlow.Api;

internal sealed class ExtractionWorker(IServiceScopeFactory scopes, IConfiguration configuration, ILogger<ExtractionWorker> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Extraction:WorkerEnabled", true))
            return;

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await RunOnceAsync(stoppingToken))
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Extraction worker iteration failed ({ErrorType}).", exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task<bool> RunOnceAsync(CancellationToken ct)
    {
        ExtractionLease? lease;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IExtractionQueue>();
            lease = await queue.ClaimAsync(ct);
        }
        if (lease is null)
            return false;

        ExtractionOutcome outcome;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var extraction = scope.ServiceProvider.GetRequiredService<ExtractDocument>();
            outcome = await extraction.RunAsync(lease, ct);
        }
        await using (var scope = scopes.CreateAsyncScope())
        {
            var queue = scope.ServiceProvider.GetRequiredService<IExtractionQueue>();
            await queue.CompleteAsync(lease, outcome, ct);
        }
        return true;
    }
}
