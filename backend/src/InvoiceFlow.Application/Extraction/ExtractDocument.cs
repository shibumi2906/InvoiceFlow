using System.Diagnostics;
using InvoiceFlow.Application.Invoicing;

namespace InvoiceFlow.Application.Extraction;

public sealed class ExtractDocument(IDocumentStorage documents, IExtractionProvider provider, IExtractionValidator validator)
{
    public async Task<ExtractionOutcome> RunAsync(ExtractionLease lease, CancellationToken stoppingToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var started = Stopwatch.GetTimestamp();
        try
        {
            await using var content = documents.Open(lease.File);
            var response = await provider.ExtractAsync(lease.File, content, timeout.Token);
            timeout.Token.ThrowIfCancellationRequested();
            var suggestion = validator.Validate(response.Json);
            if (suggestion is null)
                return ExtractionOutcome.Failed(new("invalid_extraction_response"));

            return ExtractionOutcome.Success(new(lease.JobId, lease.AttemptToken, suggestion, response.Model,
                validator.SchemaVersion, response.PromptVersion, (long)Stopwatch.GetElapsedTime(started).TotalMilliseconds,
                response.InputTokens, response.OutputTokens));
        }
        catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
        {
            return ExtractionOutcome.Failed(new("provider_timeout", Retryable: true));
        }
        catch (ExtractionProviderException exception)
        {
            return ExtractionOutcome.Failed(exception.Failure);
        }
        catch (WorkflowException exception) when (exception.Code == "file_unavailable")
        {
            return ExtractionOutcome.Failed(new(exception.Code));
        }
        catch (IOException)
        {
            return ExtractionOutcome.Failed(new("provider_unavailable", Retryable: true));
        }
    }
}
