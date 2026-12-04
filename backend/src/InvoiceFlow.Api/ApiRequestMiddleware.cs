using Microsoft.AspNetCore.Antiforgery;

namespace InvoiceFlow.Api;

internal sealed class ApiRequestMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IAntiforgery antiforgery)
    {
        if (!context.Request.Path.StartsWithSegments("/api"))
        {
            await next(context);
            return;
        }

        context.Response.Headers.CacheControl = "no-store";
        if (context.GetEndpoint() is not null
            && (HttpMethods.IsPost(context.Request.Method)
                || HttpMethods.IsPatch(context.Request.Method)
                || HttpMethods.IsPut(context.Request.Method)
                || HttpMethods.IsDelete(context.Request.Method)))
        {
            try
            {
                if (!context.Request.Headers.TryGetValue(AuthEndpoints.CsrfHeader, out var token)
                    || token.Count != 1 || string.IsNullOrWhiteSpace(token[0]))
                {
                    await Problems.WriteAsync(context, 400, "invalid_csrf", "The request token is missing or invalid.");
                    return;
                }

                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                await Problems.WriteAsync(context, 400, "invalid_csrf", "The request token is missing or invalid.");
                return;
            }
        }

        await next(context);
    }
}
