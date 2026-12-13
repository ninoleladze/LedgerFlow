using LedgerFlow.Payments.Api.Data;
using LedgerFlow.Payments.Api.Endpoints;
using LedgerFlow.Payments.Api.Risk;
using LedgerFlow.Payments.Api.Saga;
using LedgerFlow.ServiceDefaults;
using MassTransit;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("payments");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.Configure<RiskOptions>(builder.Configuration.GetSection(RiskOptions.Section));
builder.Services.AddPostgresDbContext<PaymentsDbContext>("Payments");
builder.Services.AddLedgerFlowMessaging<PaymentsDbContext>(x =>
{
    x.AddSagaStateMachine<PaymentStateMachine, PaymentState>()
        .EntityFrameworkRepository(r =>
        {
            r.ConcurrencyMode = ConcurrencyMode.Optimistic;
            r.ExistingDbContext<PaymentsDbContext>();
            r.UsePostgres();
        });

    x.AddConsumer<RiskCheckConsumer>();
});

var app = builder.Build();

await app.MigrateDatabaseAsync<PaymentsDbContext>();

app.MapServiceDefaults();
app.MapPaymentEndpoints();

app.Run();
