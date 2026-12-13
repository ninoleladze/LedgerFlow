using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LedgerFlow.ServiceDefaults;

public static class DatabaseExtensions
{
    /// <summary>Registers a PostgreSQL DbContext. The connection string is read lazily so tests can override it.</summary>
    public static IServiceCollection AddPostgresDbContext<TDbContext>(this IServiceCollection services, string connectionName)
        where TDbContext : DbContext
    {
        services.AddDbContext<TDbContext>((sp, options) =>
        {
            var connectionString = sp.GetRequiredService<IConfiguration>().GetConnectionString(connectionName)
                ?? throw new InvalidOperationException($"Connection string '{connectionName}' is not configured.");
            options.UseNpgsql(connectionString);
        });

        services.AddHealthChecks().AddDbContextCheck<TDbContext>($"{connectionName.ToLowerInvariant()}-db");
        return services;
    }

    /// <summary>Applies pending EF Core migrations at startup, waiting for the database to come up.</summary>
    public static async Task MigrateDatabaseAsync<TDbContext>(this IHost app, CancellationToken cancellationToken = default)
        where TDbContext : DbContext
    {
        using var scope = app.Services.CreateScope();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Migrations");
        var db = scope.ServiceProvider.GetRequiredService<TDbContext>();

        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await db.Database.MigrateAsync(cancellationToken);
                logger.LogInformation("Database for {DbContext} is up to date", typeof(TDbContext).Name);
                return;
            }
            catch (Exception ex) when (attempt < 10 && ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Database not ready (attempt {Attempt}), retrying", attempt);
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
            }
        }
    }
}
