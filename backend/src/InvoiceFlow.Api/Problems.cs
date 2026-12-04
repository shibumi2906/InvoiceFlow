using Microsoft.AspNetCore.Diagnostics;
using InvoiceFlow.Application.Invoicing;

namespace InvoiceFlow.Api;

internal static class Problems
{
    internal static IResult Create(int status, string code, string title, IReadOnlyDictionary<string, object?>? details = null)
    {
        var extensions = details is null ? new Dictionary<string, object?>() : new Dictionary<string, object?>(details);
        extensions["code"] = code;
        return Results.Problem(
            statusCode: status,
            type: $"urn:invoiceflow:problem:{code}",
            title: title,
            extensions: extensions);
    }

    internal static Task WriteAsync(HttpContext context, int status, string code, string title) =>
        Create(status, code, title).ExecuteAsync(context);
}

internal sealed class RequestExceptionHandler : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext context, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is WorkflowException workflow)
        {
            var status = workflow.Failure switch
            {
                WorkflowFailure.Invalid => 400,
                WorkflowFailure.Forbidden => 403,
                WorkflowFailure.Missing => 404,
                WorkflowFailure.Conflict => 409,
                WorkflowFailure.Validation => 422,
                WorkflowFailure.TooLarge => 413,
                WorkflowFailure.Unsupported => 415,
                WorkflowFailure.Unavailable => 503,
                _ => 500
            };
            await Problems.Create(status, workflow.Code, workflow.Message, workflow.Extensions).ExecuteAsync(context);
            return true;
        }

        if (exception is not BadHttpRequestException badRequest)
        {
            return false;
        }

        var tooLarge = badRequest.StatusCode == 413 && context.Request.Path == "/api/invoices";
        await Problems.WriteAsync(context, badRequest.StatusCode, tooLarge ? "file_too_large" : "invalid_request",
            tooLarge ? "The multipart request exceeds 21 MiB." : "The request is invalid.");
        return true;
    }
}
