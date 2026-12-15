using DinoSplicer.Api.Data;
using DinoSplicer.Api.Observability;

using FluentAssertions;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace DinoSplicer.Api.Tests.Observability;

public class DatabaseHealthCheckTests
{
    [Fact]
    public async Task CheckHealthAsync_WhenDatabaseIsUnreachable_ReturnsUnhealthy()
    {
        DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=1;Database=dinosplicer;Username=postgres;Password=postgres;Timeout=1")
            .Options;

        await using AppDbContext dbContext = new(options);
        DatabaseHealthCheck check = new(dbContext);
        HealthCheckContext context = new()
        {
            Registration = new HealthCheckRegistration(DatabaseHealthCheck.Name, check, HealthStatus.Unhealthy, null),
        };

        HealthCheckResult result = await check.CheckHealthAsync(context, CancellationToken.None);

        result.Status.Should().Be(HealthStatus.Unhealthy);
    }

    [Fact]
    public async Task CheckHealthAsync_WhenDbContextIsDisposed_ReturnsUnhealthyWithException()
    {
        DbContextOptions<AppDbContext> options = new DbContextOptionsBuilder<AppDbContext>()
            .UseNpgsql("Host=127.0.0.1;Port=5432;Database=dinosplicer;Username=postgres;Password=postgres")
            .Options;

        AppDbContext dbContext = new(options);
        await dbContext.DisposeAsync();

        DatabaseHealthCheck check = new(dbContext);
        HealthCheckContext context = new()
        {
            Registration = new HealthCheckRegistration(DatabaseHealthCheck.Name, check, HealthStatus.Unhealthy, null),
        };

        HealthCheckResult result = await check.CheckHealthAsync(context, CancellationToken.None);

        result.Status.Should().Be(HealthStatus.Unhealthy);
        result.Exception.Should().BeOfType<ObjectDisposedException>();
    }
}
