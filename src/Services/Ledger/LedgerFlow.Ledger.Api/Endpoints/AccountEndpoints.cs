using LedgerFlow.Ledger.Api.Data;
using LedgerFlow.Ledger.Api.Domain;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Ledger.Api.Endpoints;

public sealed record OpenAccountRequest(string OwnerName, string Currency);

public sealed record DepositRequest(decimal Amount, string? Reference);

public sealed record AccountResponse(
    Guid Id, string OwnerName, string Currency, string Type,
    decimal Balance, decimal Held, decimal Available, DateTimeOffset CreatedAt)
{
    public static AccountResponse From(Account a) =>
        new(a.Id, a.OwnerName, a.Currency, a.Type.ToString(), a.Balance, a.Held, a.Available, a.CreatedAt);
}

public sealed record StatementLine(Guid JournalEntryId, string Description, decimal Amount, DateTimeOffset BookedAt);

public sealed record TrialBalanceLine(string Currency, decimal Total, int Accounts);

public sealed record ReconciliationResult(Guid AccountId, decimal CachedBalance, decimal PostedBalance, bool Matches);

public static class AccountEndpoints
{
    public static IEndpointRouteBuilder MapAccountEndpoints(this IEndpointRouteBuilder app)
    {
        var accounts = app.MapGroup("/api/accounts").WithTags("Accounts");

        accounts.MapPost("/", OpenAccount).WithSummary("Open a customer account");
        accounts.MapGet("/{id:guid}", GetAccount).WithSummary("Balance, held and available amounts");
        accounts.MapPost("/{id:guid}/deposits", Deposit).WithSummary("Fund an account from the external funding account");
        accounts.MapGet("/{id:guid}/statement", GetStatement).WithSummary("Postings that touched the account, newest first");
        accounts.MapGet("/{id:guid}/reconciliation", Reconcile).WithSummary("Compare the cached balance with the sum of postings");

        app.MapGet("/api/ledger/trial-balance", TrialBalance)
            .WithTags("Ledger")
            .WithSummary("Sum of every account per currency. Always zero in a correct double-entry ledger.");

        return app;
    }

    private static async Task<Results<Created<AccountResponse>, ProblemHttpResult>> OpenAccount(
        OpenAccountRequest request, LedgerDbContext db, TimeProvider clock, CancellationToken ct)
    {
        try
        {
            var account = Account.OpenCustomer(request.OwnerName, request.Currency, clock.GetUtcNow());
            db.Accounts.Add(account);
            await db.SaveChangesAsync(ct);
            return TypedResults.Created($"/api/accounts/{account.Id}", AccountResponse.From(account));
        }
        catch (LedgerException ex)
        {
            return Problem(ex, StatusCodes.Status400BadRequest);
        }
    }

    private static async Task<Results<Ok<AccountResponse>, NotFound>> GetAccount(Guid id, LedgerDbContext db, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        return account is null ? TypedResults.NotFound() : TypedResults.Ok(AccountResponse.From(account));
    }

    private static async Task<Results<Ok<AccountResponse>, NotFound, ProblemHttpResult>> Deposit(
        Guid id, DepositRequest request, LedgerDbContext db, TimeProvider clock, CancellationToken ct)
    {
        if (!Money.IsValidAmount(request.Amount))
            return TypedResults.Problem("Amount must be positive with at most two decimal places.", statusCode: StatusCodes.Status400BadRequest);

        var currency = await db.Accounts.Where(a => a.Id == id).Select(a => a.Currency).SingleOrDefaultAsync(ct);
        if (currency is null)
            return TypedResults.NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        var fundingId = LedgerDbContext.FundingAccountIds[currency];
        var accounts = await db.LockAccountsAsync([id, fundingId], ct);
        var account = accounts[id];
        if (account.Type != AccountType.Customer)
            return TypedResults.Problem("Deposits are only allowed into customer accounts.", statusCode: StatusCodes.Status400BadRequest);

        var description = string.IsNullOrWhiteSpace(request.Reference) ? "Deposit" : $"Deposit: {request.Reference.Trim()}";
        db.JournalEntries.Add(JournalEntry.Create(
            description[..Math.Min(description.Length, 300)],
            [(accounts[fundingId], -request.Amount), (account, request.Amount)],
            clock.GetUtcNow()));

        await db.SaveChangesAsync(ct);
        await transaction.CommitAsync(ct);
        return TypedResults.Ok(AccountResponse.From(account));
    }

    private static async Task<Results<Ok<List<StatementLine>>, NotFound>> GetStatement(
        Guid id, LedgerDbContext db, CancellationToken ct, int take = 50)
    {
        if (!await db.Accounts.AnyAsync(a => a.Id == id, ct))
            return TypedResults.NotFound();

        var lines = await db.Postings.AsNoTracking()
            .Where(p => p.AccountId == id)
            .Join(db.JournalEntries, p => p.JournalEntryId, e => e.Id,
                (p, e) => new StatementLine(e.Id, e.Description, p.Amount, e.CreatedAt))
            .OrderByDescending(l => l.BookedAt)
            .Take(Math.Clamp(take, 1, 500))
            .ToListAsync(ct);

        return TypedResults.Ok(lines);
    }

    private static async Task<Results<Ok<ReconciliationResult>, NotFound>> Reconcile(Guid id, LedgerDbContext db, CancellationToken ct)
    {
        var account = await db.Accounts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, ct);
        if (account is null)
            return TypedResults.NotFound();

        var posted = await db.Postings.Where(p => p.AccountId == id).SumAsync(p => (decimal?)p.Amount, ct) ?? 0m;
        return TypedResults.Ok(new ReconciliationResult(id, account.Balance, posted, posted == account.Balance));
    }

    private static async Task<Ok<List<TrialBalanceLine>>> TrialBalance(LedgerDbContext db, CancellationToken ct)
    {
        var totals = await db.Accounts.AsNoTracking()
            .GroupBy(a => a.Currency)
            .Select(g => new { Currency = g.Key, Total = g.Sum(a => a.Balance), Accounts = g.Count() })
            .ToListAsync(ct);
        return TypedResults.Ok(totals
            .OrderBy(t => t.Currency)
            .Select(t => new TrialBalanceLine(t.Currency, t.Total, t.Accounts))
            .ToList());
    }

    private static ProblemHttpResult Problem(LedgerException ex, int status) =>
        TypedResults.Problem(ex.Message, statusCode: status, extensions: new Dictionary<string, object?> { ["code"] = ex.Code });
}
