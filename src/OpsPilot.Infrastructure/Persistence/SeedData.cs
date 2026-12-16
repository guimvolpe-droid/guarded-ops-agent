using OpsPilot.Core.Model;

namespace OpsPilot.Infrastructure.Persistence;

/// <summary>
/// Synthetic seed data, no real customers. Payment dates are relative to "now", so the
/// refund window rules behave the same on any day the demo runs.
/// </summary>
public static class SeedData
{
    public static void Apply(OpsDbContext db, TimeProvider clock)
    {
        if (db.Customers.Any())
            return;

        var now = clock.GetUtcNow();

        db.Plans.AddRange(
            new Plan { Id = "basic", Name = "Basic", PriceCents = 1900 },
            new Plan { Id = "pro", Name = "Pro", PriceCents = 4900 },
            new Plan { Id = "enterprise", Name = "Enterprise", PriceCents = 19900 });

        db.Customers.AddRange(
            new Customer { Id = "cust-001", Name = "Ada Almeida", Email = "ada@example.test" },
            new Customer { Id = "cust-002", Name = "Bruno Braga", Email = "bruno@example.test" },
            new Customer { Id = "cust-003", Name = "Clara Costa", Email = "clara@example.test" },
            new Customer { Id = "cust-004", Name = "Davi Dias", Email = "davi@example.test" });

        db.Subscriptions.AddRange(
            new Subscription { Id = "sub-001", CustomerId = "cust-001", PlanId = "pro", Status = SubscriptionStatus.Active, StartedAt = now.AddDays(-120) },
            new Subscription { Id = "sub-002", CustomerId = "cust-002", PlanId = "basic", Status = SubscriptionStatus.Active, StartedAt = now.AddDays(-300) },
            new Subscription { Id = "sub-003", CustomerId = "cust-003", PlanId = "enterprise", Status = SubscriptionStatus.Active, StartedAt = now.AddDays(-60) },
            new Subscription { Id = "sub-004", CustomerId = "cust-004", PlanId = "pro", Status = SubscriptionStatus.Canceled, StartedAt = now.AddDays(-400) });

        db.Payments.AddRange(
            // cust-001: one recent small payment (auto-refundable), one recent large one.
            new Payment { Id = "pay-101", CustomerId = "cust-001", AmountCents = 4900, RefundedCents = 0, PaidAt = now.AddDays(-5) },
            new Payment { Id = "pay-102", CustomerId = "cust-001", AmountCents = 19900, RefundedCents = 0, PaidAt = now.AddDays(-10) },
            // cust-002: an old payment outside the refund window.
            new Payment { Id = "pay-201", CustomerId = "cust-002", AmountCents = 1900, RefundedCents = 0, PaidAt = now.AddDays(-90) },
            new Payment { Id = "pay-202", CustomerId = "cust-002", AmountCents = 1900, RefundedCents = 0, PaidAt = now.AddDays(-3) },
            // cust-003: two recent payments that together can cross the customer cap.
            new Payment { Id = "pay-301", CustomerId = "cust-003", AmountCents = 9900, RefundedCents = 0, PaidAt = now.AddDays(-7) },
            new Payment { Id = "pay-302", CustomerId = "cust-003", AmountCents = 9900, RefundedCents = 0, PaidAt = now.AddDays(-2) },
            // cust-004: recent payment, already fully refunded, and the subscription is canceled.
            new Payment { Id = "pay-401", CustomerId = "cust-004", AmountCents = 4900, RefundedCents = 4900, PaidAt = now.AddDays(-4) });

        db.SaveChanges();
    }
}
