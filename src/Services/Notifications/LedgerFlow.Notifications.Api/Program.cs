using LedgerFlow.Notifications.Api.Consumers;
using LedgerFlow.Notifications.Api.Data;
using LedgerFlow.ServiceDefaults;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

builder.AddServiceDefaults("notifications");
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddPostgresDbContext<NotificationsDbContext>("Notifications");
builder.Services.AddLedgerFlowMessaging<NotificationsDbContext>(x => x.AddConsumer<PaymentNotificationsConsumer>());

var app = builder.Build();

await app.MigrateDatabaseAsync<NotificationsDbContext>();

app.MapServiceDefaults();

app.MapGet("/api/notifications", async (Guid accountId, NotificationsDbContext db, CancellationToken ct, int take = 50) =>
        await db.Notifications.AsNoTracking()
            .Where(n => n.AccountId == accountId)
            .OrderByDescending(n => n.CreatedAt)
            .Take(Math.Clamp(take, 1, 200))
            .Select(n => new { n.Id, n.PaymentId, Kind = n.Kind.ToString(), n.Message, n.CreatedAt })
            .ToListAsync(ct))
    .WithTags("Notifications")
    .WithSummary("Notifications delivered to an account, newest first");

app.Run();
