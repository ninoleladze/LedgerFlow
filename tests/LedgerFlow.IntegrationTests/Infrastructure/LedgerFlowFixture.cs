using LedgerFlow.Ledger.Api.Data;
using LedgerFlow.Payments.Api.Data;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Npgsql;
using Testcontainers.PostgreSql;
using Testcontainers.RabbitMq;

namespace LedgerFlow.IntegrationTests.Infrastructure;

/// <summary>
/// Starts real PostgreSQL and RabbitMQ containers and hosts the Ledger and Payments services
/// in-process against them, so tests exercise the actual broker, outbox, saga and SQL.
/// </summary>
public sealed class LedgerFlowFixture : IAsyncLifetime
{
    public const decimal RiskLimit = 500m;

    private readonly PostgreSqlContainer _postgres = new PostgreSqlBuilder("postgres:17-alpine").Build();
    private readonly RabbitMqContainer _rabbit = new RabbitMqBuilder("rabbitmq:4-management-alpine").Build();

    private WebApplicationFactory<LedgerDbContext>? _ledger;
    private WebApplicationFactory<PaymentsDbContext>? _payments;

    public HttpClient Ledger { get; private set; } = null!;
    public HttpClient Payments { get; private set; } = null!;

    public async Task InitializeAsync()
    {
        if (!DockerProbe.IsAvailable)
            return;

        await Task.WhenAll(_postgres.StartAsync(), _rabbit.StartAsync());

        var rabbit = _rabbit.GetConnectionString();
        string Database(string name) => new NpgsqlConnectionStringBuilder(_postgres.GetConnectionString()) { Database = name }.ConnectionString;

        _ledger = new WebApplicationFactory<LedgerDbContext>().WithWebHostBuilder(b => b
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Ledger", Database("ledger"))
            .UseSetting("ConnectionStrings:RabbitMq", rabbit));

        _payments = new WebApplicationFactory<PaymentsDbContext>().WithWebHostBuilder(b => b
            .UseEnvironment("Testing")
            .UseSetting("ConnectionStrings:Payments", Database("payments"))
            .UseSetting("ConnectionStrings:RabbitMq", rabbit)
            .UseSetting("Risk:SinglePaymentLimit", RiskLimit.ToString(System.Globalization.CultureInfo.InvariantCulture))
            .UseSetting("Risk:MaxPaymentsPerMinute", "1000"));

        Ledger = _ledger.CreateClient();
        Payments = _payments.CreateClient();
    }

    public async Task DisposeAsync()
    {
        if (_payments is not null)
            await _payments.DisposeAsync();
        if (_ledger is not null)
            await _ledger.DisposeAsync();
        await _rabbit.DisposeAsync();
        await _postgres.DisposeAsync();
    }
}

[CollectionDefinition(Name)]
public sealed class LedgerFlowCollection : ICollectionFixture<LedgerFlowFixture>
{
    public const string Name = "LedgerFlow";
}
