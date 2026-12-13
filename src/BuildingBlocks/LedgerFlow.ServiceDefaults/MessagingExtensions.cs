using System.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace LedgerFlow.ServiceDefaults;

public static class MessagingExtensions
{
    /// <summary>
    /// Registers MassTransit on RabbitMQ with the Entity Framework transactional outbox.
    /// <list type="bullet">
    /// <item>Bus outbox: messages published from an HTTP request are stored in the same
    /// database transaction as the business change and delivered afterwards.</item>
    /// <item>Consumer outbox/inbox: every receive endpoint de-duplicates redelivered messages
    /// and commits its outgoing messages atomically with its own state changes.</item>
    /// <item>Retries: optimistic-concurrency conflicts and transient faults are retried
    /// with a fresh DbContext per attempt.</item>
    /// </list>
    /// </summary>
    public static IServiceCollection AddLedgerFlowMessaging<TDbContext>(
        this IServiceCollection services,
        Action<IBusRegistrationConfigurator> configureConsumers)
        where TDbContext : DbContext
    {
        services.AddMassTransit(x =>
        {
            x.SetKebabCaseEndpointNameFormatter();

            x.AddEntityFrameworkOutbox<TDbContext>(o =>
            {
                o.UsePostgres();
                o.UseBusOutbox();
                // Ledger consumers lock account rows (SELECT ... FOR UPDATE); under READ COMMITTED a waiting
                // transaction then sees the latest committed balance instead of failing to serialize.
                o.IsolationLevel = IsolationLevel.ReadCommitted;
                o.QueryDelay = TimeSpan.FromMilliseconds(250);
                o.DuplicateDetectionWindow = TimeSpan.FromMinutes(30);
            });

            x.AddConfigureEndpointsCallback((context, _, endpoint) =>
            {
                endpoint.UseMessageRetry(r =>
                {
                    r.Intervals(25, 50, 100, 250, 500, 1000, 2000);
                    r.Handle<DbUpdateConcurrencyException>();
                    r.Handle<DbUpdateException>();
                    r.Handle<TimeoutException>();
                });
                endpoint.UseEntityFrameworkOutbox<TDbContext>(context);
            });

            configureConsumers(x);

            x.UsingRabbitMq((context, cfg) =>
            {
                var configuration = context.GetRequiredService<IConfiguration>();
                var connectionString = configuration.GetConnectionString("RabbitMq") ?? "amqp://guest:guest@localhost:5672";
                cfg.Host(new Uri(connectionString), _ => { });
                cfg.ConfigureEndpoints(context);
            });
        });

        return services;
    }
}
