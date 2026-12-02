using System.Net.Http.Json;
using Npgsql;

namespace ERP.IntegrationTests.Infrastructure;

/// <summary>La migración contable es obligatoria: su ausencia debe fallar, nunca omitir las pruebas.</summary>
internal static class AccountingSchemaPrerequisite
{
    public static async Task RequireAsync(PostgresFixture db, CancellationToken ct)
    {
        await using var connection = new NpgsqlConnection(db.MigratorConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT to_regclass('accounting.accounts')::text", connection);
        var table = await command.ExecuteScalarAsync(ct);
        Assert.True(table is string, "Falta accounting.accounts: revise InitialAccounting y su registro en DatabaseMigrator. Las pruebas no crean tablas por fuera de las migraciones.");
    }

    /// <summary>
    /// Prepara explícitamente los doce meses abiertos del año para la empresa del cliente HTTP,
    /// ya que los períodos nunca se crean automáticamente al contabilizar.
    /// </summary>
    public static async Task EnsureOpenYearAsync(HttpClient client, int year, CancellationToken ct)
    {
        using var response = await client.PostAsJsonAsync("/api/v1/accounting/periods/generate-year", new { year }, ct);
        response.EnsureSuccessStatusCode();
    }
}
