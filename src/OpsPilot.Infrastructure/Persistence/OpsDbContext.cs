using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using OpsPilot.Core.Model;

namespace OpsPilot.Infrastructure.Persistence;

public sealed class OpsDbContext : DbContext
{
    public OpsDbContext(DbContextOptions<OpsDbContext> options) : base(options) { }

    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Plan> Plans => Set<Plan>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<Payment> Payments => Set<Payment>();
    public DbSet<Refund> Refunds => Set<Refund>();
    public DbSet<Escalation> Escalations => Set<Escalation>();
    public DbSet<PendingAction> PendingActions => Set<PendingAction>();
    public DbSet<AuditEvent> AuditEvents => Set<AuditEvent>();
    public DbSet<AgentRun> AgentRuns => Set<AgentRun>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // SQLite has no native DateTimeOffset, so timestamps are stored as a long that
        // SQLite can order and compare. The order is only correct while every value has
        // the same offset, which holds because the app writes UTC only.
        configurationBuilder.Properties<DateTimeOffset>()
            .HaveConversion<DateTimeOffsetToBinaryConverter>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Subscription>().HasIndex(s => s.CustomerId);
        modelBuilder.Entity<Payment>().HasIndex(p => p.CustomerId);
        modelBuilder.Entity<Refund>().HasIndex(r => r.CustomerId);
        modelBuilder.Entity<PendingAction>().HasIndex(a => a.Status);
        modelBuilder.Entity<AuditEvent>().HasIndex(a => a.RunId);
    }
}
