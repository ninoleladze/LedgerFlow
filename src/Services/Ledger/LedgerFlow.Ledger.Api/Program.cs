using LedgerFlow.Ledger.Api.Consumers;
using LedgerFlow.Ledger.Api.Data;
using LedgerFlow.Ledger.Api.Endpoints;
using LedgerFlow.ServiceDefaults;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("ledger");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddPostgresDbContext<LedgerDbContext>("Ledger");
builder.Services.AddLedgerFlowMessaging<LedgerDbContext>(x =>
{
    x.AddConsumer<ReserveFundsConsumer>();
    x.AddConsumer<CaptureFundsConsumer>();
    x.AddConsumer<ReleaseFundsConsumer>();
});

var app = builder.Build();

await app.MigrateDatabaseAsync<LedgerDbContext>();

app.MapServiceDefaults();
app.MapAccountEndpoints();

app.Run();
