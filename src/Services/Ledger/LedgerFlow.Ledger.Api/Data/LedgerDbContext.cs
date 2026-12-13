using LedgerFlow.Ledger.Api.Domain;
using MassTransit;
using Microsoft.EntityFrameworkCore;

namespace LedgerFlow.Ledger.Api.Data;

public sealed class LedgerDbContext(DbContextOptions<LedgerDbContext> options) : DbContext(options)
{
    /// <summary>Deterministic ids for the per-currency external funding accounts.</summary>
    public static readonly IReadOnlyDictionary<string, Guid> FundingAccountIds = new Dictionary<string, Guid>
    {
        ["GEL"] = Guid.Parse("00000000-0000-0000-0000-000000000981"),
        ["USD"] = Guid.Parse("00000000-0000-0000-0000-000000000840"),
        ["EUR"] = Guid.Parse("00000000-0000-0000-0000-000000000978"),
    };

    public DbSet<Account> Accounts => Set<Account>();
    public DbSet<JournalEntry> JournalEntries => Set<JournalEntry>();
    public DbSet<Posting> Postings => Set<Posting>();
    public DbSet<Hold> Holds => Set<Hold>();

    /// <summary>
    /// Loads and row-locks accounts (<c>SELECT ... FOR UPDATE</c>) in a stable order, so concurrent
    /// payments touching the same accounts queue up instead of conflicting or deadlocking.
    /// Must run inside a transaction.
    /// </summary>
    public async Task<Dictionary<Guid, Account>> LockAccountsAsync(IReadOnlyCollection<Guid> ids, CancellationToken ct)
    {
        var distinct = ids.Distinct().ToArray();
        return await Accounts
            .FromSql($"SELECT *, xmin FROM accounts WHERE \"Id\" = ANY({distinct}) ORDER BY \"Id\" FOR UPDATE")
            .ToDictionaryAsync(a => a.Id, ct);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Account>(account =>
        {
            account.ToTable("accounts");
            account.HasKey(a => a.Id);
            account.Property(a => a.OwnerName).HasMaxLength(200).IsRequired();
            account.Property(a => a.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
            account.Property(a => a.Balance).HasPrecision(19, 2);
            account.Property(a => a.Held).HasPrecision(19, 2);
            account.Property(a => a.Version).IsRowVersion(); // maps to PostgreSQL xmin
            account.Ignore(a => a.Available);
            account.ToTable(t =>
            {
                t.HasCheckConstraint("ck_accounts_held_non_negative", "\"Held\" >= 0");
                t.HasCheckConstraint("ck_accounts_customer_not_overdrawn", "\"Type\" <> 0 OR \"Balance\" - \"Held\" >= 0");
            });

            var seededAt = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
            account.HasData(FundingAccountIds.Select(kv => Account.ExternalFunding(kv.Value, kv.Key, seededAt)));
        });

        modelBuilder.Entity<JournalEntry>(entry =>
        {
            entry.ToTable("journal_entries");
            entry.HasKey(e => e.Id);
            entry.Property(e => e.Description).HasMaxLength(300).IsRequired();
            entry.Property(e => e.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
            entry.HasIndex(e => e.PaymentId).IsUnique().HasFilter("\"PaymentId\" IS NOT NULL");
            entry.HasMany(e => e.Postings).WithOne().HasForeignKey(p => p.JournalEntryId);
            entry.Navigation(e => e.Postings).HasField("_postings").UsePropertyAccessMode(PropertyAccessMode.Field);
        });

        modelBuilder.Entity<Posting>(posting =>
        {
            posting.ToTable("postings", t => t.HasCheckConstraint("ck_postings_non_zero", "\"Amount\" <> 0"));
            posting.HasKey(p => p.Id);
            posting.Property(p => p.Amount).HasPrecision(19, 2);
            posting.HasOne<Account>().WithMany().HasForeignKey(p => p.AccountId).OnDelete(DeleteBehavior.Restrict);
            posting.HasIndex(p => p.AccountId);
        });

        modelBuilder.Entity<Hold>(hold =>
        {
            hold.ToTable("holds", t => t.HasCheckConstraint("ck_holds_positive", "\"Amount\" > 0"));
            hold.HasKey(h => h.Id);
            hold.Property(h => h.Amount).HasPrecision(19, 2);
            hold.Property(h => h.Currency).HasMaxLength(3).IsFixedLength().IsRequired();
            hold.HasIndex(h => h.PaymentId).IsUnique();
            hold.HasOne<Account>().WithMany().HasForeignKey(h => h.AccountId).OnDelete(DeleteBehavior.Restrict);
        });

        // MassTransit transactional outbox + inbox tables.
        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
    }
}
