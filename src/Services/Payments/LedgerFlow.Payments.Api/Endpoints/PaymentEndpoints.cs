using LedgerFlow.Contracts;
using LedgerFlow.Payments.Api.Data;
using LedgerFlow.Payments.Api.Domain;
using LedgerFlow.ServiceDefaults;
using MassTransit;
using Microsoft.AspNetCore.Http.HttpResults;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LedgerFlow.Payments.Api.Endpoints;

public sealed record CreatePaymentRequest(Guid SourceAccountId, Guid DestinationAccountId, decimal Amount, string Currency);

public sealed record PaymentResponse(
    Guid Id,
    string Status,
    Guid SourceAccountId,
    Guid DestinationAccountId,
    decimal Amount,
    string Currency,
    string? FailureReason,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);

public static class PaymentEndpoints
{
    public const string IdempotencyHeader = "Idempotency-Key";
    public const string ReplayHeader = "Idempotent-Replayed";

    public static IEndpointRouteBuilder MapPaymentEndpoints(this IEndpointRouteBuilder app)
    {
        var payments = app.MapGroup("/api/payments").WithTags("Payments");

        payments.MapPost("/", CreatePayment)
            .WithSummary("Submit a payment (asynchronous). Requires an Idempotency-Key header.")
            .WithDescription("Returns 202 with the new payment. Retrying with the same key and body replays the original payment (200, Idempotent-Replayed: true); the same key with a different body is rejected (422).")
            .Produces<PaymentResponse>(StatusCodes.Status202Accepted)
            .Produces<PaymentResponse>(StatusCodes.Status200OK)
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status409Conflict);
        payments.MapGet("/{id:guid}", GetPayment).WithSummary("Current saga status of a payment");
        payments.MapGet("/", ListPayments).WithSummary("Recent payments, optionally for one account");

        return app;
    }

    private static async Task<IResult> CreatePayment(
        [FromHeader(Name = IdempotencyHeader)] string? idempotencyKey,
        CreatePaymentRequest request,
        PaymentsDbContext db,
        IPublishEndpoint publisher,
        TimeProvider clock,
        LedgerFlowMetrics metrics,
        HttpContext http,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(idempotencyKey) || idempotencyKey.Length > 100)
            return TypedResults.Problem($"A {IdempotencyHeader} header (1-100 characters) is required.", statusCode: StatusCodes.Status400BadRequest);

        var errors = Validate(request);
        if (errors.Count > 0)
            return TypedResults.ValidationProblem(errors);

        var currency = request.Currency.Trim().ToUpperInvariant();

        var replay = await TryReplay(idempotencyKey, request, currency, db, http, metrics, ct);
        if (replay is not null)
            return replay;

        var paymentRequest = PaymentRequest.Accept(idempotencyKey, request.SourceAccountId, request.DestinationAccountId, request.Amount, currency, clock.GetUtcNow());
        db.PaymentRequests.Add(paymentRequest);

        // Bus outbox: the event is written to the outbox table in the same transaction as the request row.
        await publisher.Publish(new PaymentSubmitted(
            paymentRequest.Id, paymentRequest.SourceAccountId, paymentRequest.DestinationAccountId,
            paymentRequest.Amount, paymentRequest.Currency, paymentRequest.CreatedAt), ct);

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            // A concurrent request with the same key won the race: answer exactly as it was answered.
            db.ChangeTracker.Clear();
            return await TryReplay(idempotencyKey, request, currency, db, http, metrics, ct)
                ?? TypedResults.Problem("Concurrent request conflict.", statusCode: StatusCodes.Status409Conflict);
        }

        metrics.PaymentSubmitted(currency);
        return TypedResults.Accepted($"/api/payments/{paymentRequest.Id}", ToResponse(paymentRequest, null));
    }

    private static async Task<IResult?> TryReplay(
        string idempotencyKey, CreatePaymentRequest request, string currency,
        PaymentsDbContext db, HttpContext http, LedgerFlowMetrics metrics, CancellationToken ct)
    {
        var existing = await db.PaymentRequests.AsNoTracking().SingleOrDefaultAsync(r => r.IdempotencyKey == idempotencyKey, ct);
        if (existing is null)
            return null;

        if (existing.RequestHash != PaymentRequest.Hash(request.SourceAccountId, request.DestinationAccountId, request.Amount, currency))
        {
            return TypedResults.Problem(
                $"This {IdempotencyHeader} was already used with a different request body.",
                statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        metrics.IdempotentReplay();
        http.Response.Headers[ReplayHeader] = "true";
        var saga = await db.Payments.AsNoTracking().SingleOrDefaultAsync(s => s.CorrelationId == existing.Id, ct);
        return TypedResults.Ok(ToResponse(existing, saga));
    }

    private static async Task<Results<Ok<PaymentResponse>, NotFound>> GetPayment(Guid id, PaymentsDbContext db, CancellationToken ct)
    {
        var request = await db.PaymentRequests.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id, ct);
        if (request is null)
            return TypedResults.NotFound();

        var saga = await db.Payments.AsNoTracking().SingleOrDefaultAsync(s => s.CorrelationId == id, ct);
        return TypedResults.Ok(ToResponse(request, saga));
    }

    private static async Task<Ok<List<PaymentResponse>>> ListPayments(
        PaymentsDbContext db, CancellationToken ct, Guid? accountId = null, int take = 50)
    {
        var query = db.PaymentRequests.AsNoTracking();
        if (accountId is { } account)
            query = query.Where(r => r.SourceAccountId == account || r.DestinationAccountId == account);

        var rows = await query
            .OrderByDescending(r => r.CreatedAt)
            .Take(Math.Clamp(take, 1, 200))
            .GroupJoin(db.Payments, r => r.Id, s => s.CorrelationId, (r, s) => new { r, s })
            .SelectMany(x => x.s.DefaultIfEmpty(), (x, s) => new { x.r, s })
            .ToListAsync(ct);

        return TypedResults.Ok(rows.Select(x => ToResponse(x.r, x.s)).ToList());
    }

    private static PaymentResponse ToResponse(PaymentRequest request, Saga.PaymentState? saga) => new(
        request.Id,
        saga?.CurrentState is { Length: > 0 } state ? state : "Submitted",
        request.SourceAccountId,
        request.DestinationAccountId,
        request.Amount,
        request.Currency,
        saga?.FailureReason,
        request.CreatedAt,
        saga?.UpdatedAt);

    private static Dictionary<string, string[]> Validate(CreatePaymentRequest request)
    {
        var errors = new Dictionary<string, string[]>();
        if (request.SourceAccountId == Guid.Empty)
            errors["sourceAccountId"] = ["Source account is required."];
        if (request.DestinationAccountId == Guid.Empty)
            errors["destinationAccountId"] = ["Destination account is required."];
        if (request.SourceAccountId == request.DestinationAccountId && request.SourceAccountId != Guid.Empty)
            errors["destinationAccountId"] = ["Source and destination must differ."];
        if (request.Amount <= 0 || decimal.Round(request.Amount, 2) != request.Amount)
            errors["amount"] = ["Amount must be positive with at most two decimal places."];
        if (string.IsNullOrWhiteSpace(request.Currency) || request.Currency.Trim().Length != 3 || !request.Currency.Trim().All(char.IsAsciiLetter))
            errors["currency"] = ["Currency must be a three-letter ISO 4217 code."];
        return errors;
    }
}
