using System.Data.Common;

using DinoSplicer.Api.Data;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace DinoSplicer.Api.Tests.Data;

public class StartupMigrationTests(VideoApiFactory factory) : IClassFixture<VideoApiFactory>
{
    [Fact]
    public async Task HostStartup_EmptyDatabase_AppliesAllPendingMigrations()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        IEnumerable<string> pendingMigrations = await db.Database.GetPendingMigrationsAsync();
        IEnumerable<string> appliedMigrations = await db.Database.GetAppliedMigrationsAsync();

        pendingMigrations.Should().BeEmpty();
        appliedMigrations.Should().NotBeEmpty();
    }

    [Fact]
    public async Task HostStartup_EmptyDatabase_CreatesAllExpectedTables()
    {
        using IServiceScope scope = factory.Services.CreateScope();
        AppDbContext db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        List<string> tables = await GetPublicTableNamesAsync(db);

        tables.Should().Contain(
        [
            "__EFMigrationsHistory",
            "videos",
            "splice_jobs",
            "splice_outputs",
            "cut_jobs",
            "compression_jobs"
        ]);
    }

    private static async Task<List<string>> GetPublicTableNamesAsync(AppDbContext db)
    {
        DbConnection connection = db.Database.GetDbConnection();
        await db.Database.OpenConnectionAsync();
        try
        {
            await using DbCommand command = connection.CreateCommand();
            command.CommandText = """
                SELECT table_name
                FROM information_schema.tables
                WHERE table_schema = 'public'
                """;
            await using DbDataReader reader = await command.ExecuteReaderAsync();

            List<string> tables = [];
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }

            return tables;
        }
        finally
        {
            await db.Database.CloseConnectionAsync();
        }
    }
}
