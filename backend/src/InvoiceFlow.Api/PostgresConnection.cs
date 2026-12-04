using Npgsql;

namespace InvoiceFlow.Api;

internal static class PostgresConnection
{
    internal static string From(IConfiguration configuration)
    {
        if (configuration.GetConnectionString("InvoiceFlow") is { Length: > 0 } connectionString)
        {
            return connectionString;
        }

        var postgres = configuration.GetSection("Postgres");
        if (postgres["Host"] is not { Length: > 0 } host
            || postgres["Database"] is not { Length: > 0 } database
            || postgres["Username"] is not { Length: > 0 } username
            || postgres["Password"] is not { Length: > 0 } password)
        {
            throw new InvalidOperationException("Configure ConnectionStrings:InvoiceFlow or Postgres settings.");
        }

        return new NpgsqlConnectionStringBuilder
        {
            Host = host,
            Database = database,
            Username = username,
            Password = password
        }.ConnectionString;
    }
}
