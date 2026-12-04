using InvoiceFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace InvoiceFlow.Api;

internal static class AuthEndpoints
{
    internal const string CsrfHeader = "X-CSRF-TOKEN";

    internal static void MapAuthEndpoints(this WebApplication app)
    {
        var auth = app.MapGroup("/api/auth");

        auth.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            return Results.Ok(new { requestToken = tokens.RequestToken, headerName = CsrfHeader });
        }).AllowAnonymous();

        auth.MapPost("/login", LoginAsync).RequireRateLimiting("login").AllowAnonymous();
        auth.MapGet("/me", MeAsync).RequireAuthorization();
        auth.MapPost("/logout", async (SignInManager<InvoiceFlowUser> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization();
    }

    private static async Task<IResult> LoginAsync(
        LoginDto request, UserManager<InvoiceFlowUser> users, SignInManager<InvoiceFlowUser> signIn)
    {
        if (string.IsNullOrWhiteSpace(request.Email) || string.IsNullOrEmpty(request.Password)
            || request.Email.Length > 256 || request.Password.Length > 1024)
        {
            return Problems.Create(400, "invalid_request", "Email and password are required.");
        }

        var user = await users.FindByEmailAsync(request.Email.Trim());
        if (user?.IsActive != true)
        {
            return Problems.Create(401, "invalid_credentials", "Email or password is incorrect.");
        }

        var result = await signIn.CheckPasswordSignInAsync(user, request.Password, lockoutOnFailure: true);
        if (!result.Succeeded)
        {
            return Problems.Create(401, "invalid_credentials", "Email or password is incorrect.");
        }

        await signIn.SignInAsync(user, isPersistent: false);
        return Results.Ok(await ProfileAsync(user, users));
    }

    private static async Task<IResult> MeAsync(HttpContext context, UserManager<InvoiceFlowUser> users)
    {
        var user = await users.GetUserAsync(context.User);
        return user?.IsActive == true
            ? Results.Ok(await ProfileAsync(user, users))
            : Problems.Create(401, "authentication_required", "Sign in is required.");
    }

    private static async Task<SessionProfile> ProfileAsync(InvoiceFlowUser user, UserManager<InvoiceFlowUser> users) =>
        new(user.Id, user.Email!, (await users.GetRolesAsync(user)).Order(StringComparer.Ordinal).ToArray());

    private sealed record LoginDto(string? Email, string? Password);
    private sealed record SessionProfile(Guid Id, string Email, string[] Roles);
}
