using InvoiceFlow.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Xunit;

namespace InvoiceFlow.IntegrationTests;

public class PostgresFixture : IAsyncLifetime
{
    internal const string DemoPassword = "Test-fixture-Password26!";
    private readonly string database = $"invoiceflow_test_{Guid.NewGuid():N}";
    internal string DocumentRoot { get; } = Path.Combine(Path.GetTempPath(), $"invoiceflow-documents-{Guid.NewGuid():N}");
    private readonly string adminConnection = Environment.GetEnvironmentVariable("INVOICEFLOW_TEST_CONNECTION_STRING")
        ?? throw new InvalidOperationException("Set INVOICEFLOW_TEST_CONNECTION_STRING for a disposable PostgreSQL test server.");
    private bool created;
    private string connection = null!;
    protected virtual bool ExtractionWorkerEnabled => true;

    internal WebApplicationFactory<Program> Factory { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        await ExecuteAdminAsync($"CREATE DATABASE {database}");
        created = true;

        connection = new NpgsqlConnectionStringBuilder(adminConnection)
        {
            Database = database,
            Pooling = false
        }.ConnectionString;

        Factory = CreateFactory(ExtractionWorkerEnabled);

        await using var scope = Factory.Services.CreateAsyncScope();
        var provisioner = scope.ServiceProvider.GetRequiredService<DatabaseProvisioner>();
        await provisioner.ApplyAsync(DemoPassword, CancellationToken.None);
        await provisioner.ApplyAsync("A-Different-DemoPassword26!", CancellationToken.None);
    }

    internal async Task RestartAsync(bool workerEnabled)
    {
        await Factory.DisposeAsync();
        Factory = CreateFactory(workerEnabled);
    }

    private WebApplicationFactory<Program> CreateFactory(bool workerEnabled) =>
        new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            builder.UseSetting("ConnectionStrings:InvoiceFlow", connection);
            builder.UseSetting("Documents:Root", DocumentRoot);
            builder.UseSetting("Extraction:Provider", "Fake");
            builder.UseSetting("Extraction:WorkerEnabled", workerEnabled.ToString());
            builder.ConfigureServices(services => services.AddDataProtection().UseEphemeralDataProtectionProvider());
        });

    public async ValueTask DisposeAsync()
    {
        if (Factory is not null)
        {
            await Factory.DisposeAsync();
        }

        if (created)
        {
            await ExecuteAdminAsync($"DROP DATABASE {database} WITH (FORCE)");
        }
        if (Directory.Exists(DocumentRoot))
        {
            Directory.Delete(DocumentRoot, recursive: true);
        }
    }

    private async Task ExecuteAdminAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(adminConnection);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
