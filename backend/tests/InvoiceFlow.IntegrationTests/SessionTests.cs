using System.Net;
using System.Net.Http.Json;
using InvoiceFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace InvoiceFlow.IntegrationTests;

public sealed class SessionTests(PostgresFixture fixture) : IClassFixture<PostgresFixture>
{
    private static CancellationToken TestCancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task MigratedDatabaseIsHealthyAndDemoUserCanSignInAndOut()
    {
        using var client = CreateClient();

        using var health = await client.GetAsync("/health", TestCancellation);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var guest = await client.GetAsync("/api/auth/me", TestCancellation);
        await AssertProblemAsync(guest, HttpStatusCode.Unauthorized, "authentication_required");

        using var login = await LoginAsync(client, "operator@example.test");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var profile = await login.Content.ReadFromJsonAsync<SessionProfile>(TestCancellation);
        Assert.NotNull(profile);
        Assert.Equal(new[] { "Operator" }, profile.Roles);
        Assert.Contains("httponly", string.Join(" ", login.Headers.GetValues("Set-Cookie")), StringComparison.OrdinalIgnoreCase);

        using var me = await client.GetAsync("/api/auth/me", TestCancellation);
        Assert.Equal(profile.Id, (await me.Content.ReadFromJsonAsync<SessionProfile>(TestCancellation))?.Id);

        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout");
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        using var logout = await client.SendAsync(request, TestCancellation);
        Assert.Equal(HttpStatusCode.NoContent, logout.StatusCode);

        using var signedOut = await client.GetAsync("/api/auth/me", TestCancellation);
        await AssertProblemAsync(signedOut, HttpStatusCode.Unauthorized, "authentication_required");
    }

    [Fact]
    public async Task LoginWithAnInvalidAntiforgeryTokenIsRejected()
    {
        using var client = CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email = "operator@example.test", password = PostgresFixture.DemoPassword })
        };
        await GetCsrfAsync(client);
        request.Headers.Add("X-CSRF-TOKEN", "invalid-token");

        using var response = await client.SendAsync(request, TestCancellation);
        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "invalid_csrf");
    }

    [Fact]
    public async Task DeactivationInvalidatesAnExistingSession()
    {
        using var client = CreateClient();
        using var login = await LoginAsync(client, "approver@example.test");
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);

        await using var scope = fixture.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<InvoiceFlowUser>>();
        var user = await users.FindByEmailAsync("approver@example.test");
        Assert.NotNull(user);
        user.IsActive = false;
        Assert.True((await users.UpdateAsync(user)).Succeeded);

        using var me = await client.GetAsync("/api/auth/me", TestCancellation);
        await AssertProblemAsync(me, HttpStatusCode.Unauthorized, "authentication_required");
    }

    private HttpClient CreateClient() => fixture.Factory.CreateClient(new WebApplicationFactoryClientOptions
    {
        BaseAddress = new Uri("https://localhost"),
        AllowAutoRedirect = false
    });

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string email)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { email, password = PostgresFixture.DemoPassword })
        };
        request.Headers.Add("X-CSRF-TOKEN", await GetCsrfAsync(client));
        return await client.SendAsync(request, TestCancellation);
    }

    private static async Task<string> GetCsrfAsync(HttpClient client)
    {
        using var response = await client.GetAsync("/api/auth/csrf", TestCancellation);
        response.EnsureSuccessStatusCode();
        var payload = await response.Content.ReadFromJsonAsync<CsrfToken>(TestCancellation);
        Assert.NotNull(payload);
        Assert.Equal("X-CSRF-TOKEN", payload.HeaderName);
        return payload.RequestToken;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, (await response.Content.ReadFromJsonAsync<ProblemCode>(TestCancellation))?.Code);
    }

    private sealed record CsrfToken(string RequestToken, string HeaderName);
    private sealed record ProblemCode(string Code);
    private sealed record SessionProfile(Guid Id, string Email, string[] Roles);
}
