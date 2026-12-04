using InvoiceFlow.Infrastructure.Documents;

namespace InvoiceFlow.Api;

internal sealed class DocumentCleanup(IServiceScopeFactory scopes, TimeProvider clock,
    ILogger<DocumentCleanup> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromHours(1), clock);
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var maintenance = scope.ServiceProvider.GetRequiredService<DocumentMaintenance>();
                await maintenance.CleanAsync(clock.GetUtcNow().UtcDateTime.AddHours(-24), stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogWarning("Document cleanup was skipped ({ErrorType}).", exception.GetType().Name);
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
