using System.Text.Json;
using InvoiceFlow.Application.Invoicing;

namespace InvoiceFlow.Application.Extraction;

public enum ExtractionJobState { Queued, Running, Succeeded, Failed }

public sealed class ExtractionJob(Guid id, Guid invoiceId)
{
    public Guid Id { get; private set; } = id;
    public Guid InvoiceId { get; private set; } = invoiceId;
    public ExtractionJobState State { get; private set; }
    public int AttemptCount { get; private set; }
    public Guid? AttemptToken { get; private set; }
    public DateTimeOffset CreatedAt { get; private set; }
    public DateTimeOffset AvailableAt { get; private set; }
    public DateTimeOffset? LeaseUntil { get; private set; }
    public DateTimeOffset? FinishedAt { get; private set; }
    public string? FailureCode { get; private set; }
}

public sealed record ExtractionResult(Guid JobId, Guid AttemptToken, string SuggestionJson, string Model,
    string SchemaVersion, string PromptVersion, long DurationMs, int? InputTokens, int? OutputTokens);

public sealed record ExtractionLease(Guid JobId, Guid InvoiceId, Guid AttemptToken, int AttemptCount, DocumentFile File);
public sealed record SupplierSuggestion(Guid Id, string Name, string MatchType);
public sealed record ExtractionDetails(int AttemptCount, string? FailureCode, DateTimeOffset? FinishedAt,
    JsonElement? Suggestion, IReadOnlyList<SupplierSuggestion> SupplierSuggestions);

public sealed record ProviderResponse(string Json, string Model, string PromptVersion, int? InputTokens = null,
    int? OutputTokens = null);
public sealed record ExtractionFailure(string Code, bool Retryable = false, TimeSpan? RetryAfter = null);
public sealed record ExtractionOutcome(ExtractionResult? Result, ExtractionFailure? Failure)
{
    public static ExtractionOutcome Success(ExtractionResult result) => new(result, null);
    public static ExtractionOutcome Failed(ExtractionFailure failure) => new(null, failure);
}

public sealed class ExtractionProviderException(ExtractionFailure failure) : Exception(failure.Code)
{
    public ExtractionFailure Failure { get; } = failure;
}

public interface IExtractionProvider
{
    Task<ProviderResponse> ExtractAsync(DocumentFile file, Stream content, CancellationToken ct);
}

public interface IExtractionValidator
{
    string SchemaVersion { get; }
    string? Validate(string json);
}

public interface IExtractionQueue
{
    Task<ExtractionLease?> ClaimAsync(CancellationToken ct);
    Task<bool> CompleteAsync(ExtractionLease lease, ExtractionOutcome outcome, CancellationToken ct);
}
