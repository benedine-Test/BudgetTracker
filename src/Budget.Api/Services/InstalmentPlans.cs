using Budget.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budget.Api.Services;

/// <summary>One payment in a plan: when it's due, what you owe the provider, and what it counts toward the budget.</summary>
/// <param name="Owed">What the provider takes: the full price plus fees, divided up.</param>
/// <param name="Counted">What it costs you: the same, or your share of it on a bill paid for others too.</param>
public record Instalment(int Number, DateOnly Due, decimal Owed, decimal Counted);

/// <summary>A plan with how far it has got.</summary>
public record PlanStatus(Transaction Purchase, IReadOnlyList<Instalment> Schedule, int Paid, decimal PaidAmount, decimal Left)
{
    public Instalment? Next => Paid < Schedule.Count ? Schedule[Paid] : null;
}

/// <summary>Spending as the budget counts it: one row per entry, or per instalment of a plan due in the period.</summary>
public record CountedSpend(int? CategoryId, Category? Category, decimal Amount);

/// <summary>Thrown for a plan change that doesn't add up; the message is for the person.</summary>
public class InstalmentPlanException(string message) : Exception(message);

/// <summary>
/// Buy now, pay later (Atome, SPayLater). The purchase keeps its full price and category, but sits on
/// no account (nothing left the bank at the till) and counts toward the budget one instalment at a time,
/// in the pay period each is due, whether or not the payment has been seen yet. The payments themselves,
/// as they come off a card or bank ("ATOME", "SPAYLATER"), are linked to the plan and filed as
/// <see cref="Seed.InstalmentPayment"/>, which never counts as spend, so nothing is counted twice.
/// </summary>
public class InstalmentPlans(BudgetDbContext db, Clock clock)
{
    public const string Atome = "Atome";
    public const string SPayLater = "SPayLater";
    public const string Other = "Other";

    /// <summary>The providers offered, with the plan lengths each sells.</summary>
    public static readonly IReadOnlyDictionary<string, int[]> Providers = new Dictionary<string, int[]>
    {
        [Atome] = [3, 6, 12],
        [SPayLater] = [1, 3, 6, 12],
        [Other] = [2, 3, 4, 6, 12, 24],
    };

    /// <summary>Words a provider's payment carries on a card or bank statement.</summary>
    private static readonly (string Provider, string[] Words)[] PaymentWords =
    [
        (Atome, ["ATOME"]),
        (SPayLater, ["SPAYLATER", "SPAY LATER", "SHOPEEPAYLATER", "SHOPEE PAYLATER", "SHOPEE PAY LATER"]),
    ];

    /// <summary>The provider a payment's wording names, if any.</summary>
    public static string? ProviderOf(string merchant)
    {
        var m = MerchantText.Normalize(merchant);
        foreach (var (provider, words) in PaymentWords)
            if (words.Any(w => m.Contains(w, StringComparison.Ordinal))) return provider;
        return null;
    }

    /// <summary>
    /// The payments, a month apart from the first. Atome takes the first at checkout. Amounts are split
    /// evenly to the cent; the last one takes the rounding, so they add up exactly.
    /// </summary>
    public static IReadOnlyList<Instalment> Schedule(Transaction plan)
    {
        if (!plan.IsPlan) return [];
        var n = plan.PlanInstalments!.Value;
        var fee = plan.PlanFee ?? 0;
        var owed = Split(plan.Amount + fee, n);
        // A bill paid for others too: only your share counts, and the fee is yours.
        var counted = Split(plan.CountedAmount + fee, n);
        var first = plan.PlanFirstDue!.Value;
        return Enumerable.Range(0, n).Select(i => new Instalment(i + 1, AddMonths(first, i), owed[i], counted[i])).ToList();
    }

    /// <summary>The first payment date a provider usually charges, for a purchase on <paramref name="bought"/>.</summary>
    public static DateOnly DefaultFirstDue(string provider, DateOnly bought) =>
        provider == Atome ? bought : AddMonths(bought, 1);

    /// <summary>
    /// Spending in [start, end) as the budget counts it. Plans count only the instalments due in the
    /// period (and nothing on the purchase date itself, unless one is due then); transfers, income and
    /// instalment payments never count.
    /// </summary>
    public async Task<List<CountedSpend>> CountedAsync(DateOnly start, DateOnly endExclusive, CancellationToken ct = default)
    {
        var from = clock.LocalDateStartToUtc(start);
        var to = clock.LocalDateStartToUtc(endExclusive);
        var plain = await db.Transactions.AsNoTracking().Include(t => t.Category)
            .Where(t => t.OccurredAtUtc >= from && t.OccurredAtUtc < to && !t.IsIncome && t.PlanProvider == null)
            .ToListAsync(ct);
        // Plans are few; load them all and keep the instalments that fall in the period.
        var plans = await db.Transactions.AsNoTracking().Include(t => t.Category)
            .Where(t => t.PlanProvider != null && !t.IsIncome).ToListAsync(ct);

        var rows = plain.Where(Counts).Select(t => new CountedSpend(t.CategoryId, t.Category, t.CountedAmount)).ToList();
        foreach (var p in plans.Where(Counts))
        {
            var due = Schedule(p).Where(i => i.Due >= start && i.Due < endExclusive).Sum(i => i.Counted);
            if (due > 0) rows.Add(new CountedSpend(p.CategoryId, p.Category, due));
        }
        return rows;
    }

    private static bool Counts(Transaction t) => t.Category?.Bucket is not (Bucket.Transfer or Bucket.Income);

    /// <summary>Total paid toward each plan, for the given plan ids.</summary>
    public static async Task<Dictionary<int, (int Count, decimal Amount)>> PaymentsAsync(BudgetDbContext db, IEnumerable<int> planIds,
        CancellationToken ct = default)
    {
        var ids = planIds.Distinct().ToList();
        if (ids.Count == 0) return [];
        // Summed after loading: SQLite can't sum decimals in SQL.
        var rows = await db.Transactions.AsNoTracking()
            .Where(t => t.PaysPlanId != null && ids.Contains(t.PaysPlanId.Value))
            .Select(t => new { Plan = t.PaysPlanId!.Value, t.Amount }).ToListAsync(ct);
        return rows.GroupBy(r => r.Plan).ToDictionary(g => g.Key, g => (g.Count(), g.Sum(r => r.Amount)));
    }

    public static PlanStatus Status(Transaction plan, (int Count, decimal Amount) paid)
    {
        var schedule = Schedule(plan);
        var total = schedule.Sum(i => i.Owed);
        // Count instalments covered by what's been paid, so one payment of two instalments ticks off two.
        var covered = 0;
        var running = 0m;
        foreach (var i in schedule)
        {
            running += i.Owed;
            if (paid.Amount + 0.01m >= running) covered++;
            else break;
        }
        return new PlanStatus(plan, schedule, covered, paid.Amount, Math.Max(0, total - paid.Amount));
    }

    /// <summary>Plans with money still to pay, the one due soonest first.</summary>
    public async Task<IReadOnlyList<PlanStatus>> OpenAsync(CancellationToken ct = default)
    {
        var plans = await db.Transactions.AsNoTracking().Include(t => t.Category)
            .Where(t => t.PlanProvider != null && !t.IsIncome).ToListAsync(ct);
        var paid = await PaymentsAsync(db, plans.Select(p => p.Id), ct);
        return plans.Where(p => p.IsPlan)
            .Select(p => Status(p, paid.GetValueOrDefault(p.Id)))
            .Where(s => s.Left > 0)
            .OrderBy(s => s.Next?.Due ?? DateOnly.MaxValue).ThenBy(s => s.Purchase.Id)
            .ToList();
    }

    /// <summary>Still to pay on all plans, in the given currency. A debt, like a card balance.</summary>
    public async Task<decimal> TotalLeftAsync(string currency, CancellationToken ct = default) =>
        (await OpenAsync(ct)).Where(s => s.Purchase.Currency == currency).Sum(s => s.Left);

    /// <summary>
    /// Makes a purchase an instalment plan, or changes its terms. The purchase comes off its account:
    /// with Atome or SPayLater the shop is paid by the provider, and your money leaves only as each
    /// payment is made.
    /// </summary>
    public async Task<Transaction> SetAsync(int id, string provider, int instalments, DateOnly? firstDue, decimal? fee,
        CancellationToken ct = default)
    {
        var t = await PurchaseAsync(id, ct);
        var name = Providers.Keys.FirstOrDefault(k => k.Equals(provider?.Trim(), StringComparison.OrdinalIgnoreCase))
                   ?? throw new InstalmentPlanException("Pick Atome, SPayLater or Other.");
        if (instalments is < 1 or > 60) throw new InstalmentPlanException("A plan has between 1 and 60 payments.");
        if (fee is < 0) throw new InstalmentPlanException("Fees can't be below zero.");
        var bought = clock.ToLocalDate(t.OccurredAtUtc);
        var first = firstDue ?? DefaultFirstDue(name, bought);
        if (first < bought) throw new InstalmentPlanException("The first payment can't be before the purchase.");

        var paid = (await PaymentsAsync(db, [id], ct)).GetValueOrDefault(id);
        var newTotal = t.Amount + (fee is > 0 ? Math.Round(fee.Value, 2) : 0);
        if (paid.Amount > newTotal + 0.01m)
            throw new InstalmentPlanException(
                $"{TransactionService.Money(paid.Amount, t.Currency)} has been paid toward this already, more than the plan's {TransactionService.Money(newTotal, t.Currency)}.");

        t.PlanProvider = name;
        t.PlanInstalments = instalments;
        t.PlanFirstDue = first;
        t.PlanFee = fee is > 0 ? Math.Round(fee.Value, 2) : null;
        t.AccountId = null;
        await db.SaveChangesAsync(ct);
        return t;
    }

    /// <summary>Paid in full after all: counts in the period it was bought again. Only while no payments are linked.</summary>
    public async Task<Transaction> ClearAsync(int id, CancellationToken ct = default)
    {
        var t = await PurchaseAsync(id, ct);
        if ((await PaymentsAsync(db, [id], ct)).ContainsKey(id))
            throw new InstalmentPlanException("Payments are linked to this plan. Unlink them first.");
        t.PlanProvider = null;
        t.PlanInstalments = null;
        t.PlanFirstDue = null;
        t.PlanFee = null;
        await db.SaveChangesAsync(ct);
        return t;
    }

    /// <summary>Links money out (a card or bank charge) as a payment toward a plan.</summary>
    public async Task<Transaction> LinkAsync(int planId, int paymentId, CancellationToken ct = default)
    {
        var plan = await PlanAsync(planId, ct);
        var payment = await db.Transactions.Include(t => t.Category).FirstOrDefaultAsync(t => t.Id == paymentId, ct)
                      ?? throw new InstalmentPlanException("That entry doesn't exist.");
        if (payment.IsIncome) throw new InstalmentPlanException("Only money going out can pay an instalment.");
        if (payment.Id == plan.Id || payment.PlanProvider is not null) throw new InstalmentPlanException("A plan can't pay another plan.");
        if (payment.PaysPlanId == planId) return payment;
        if (payment.PaysPlanId is not null) throw new InstalmentPlanException("That payment is linked to another plan. Unlink it there first.");
        await CheckFitsAsync(plan, payment.Amount, ct);
        await FileAsPaymentAsync(payment, plan.Id, ct);
        await db.SaveChangesAsync(ct);
        return payment;
    }

    /// <summary>Records a payment that isn't in the app yet (no statement or alert for it).</summary>
    public async Task<Transaction> RecordAsync(int planId, decimal amount, DateTime occurredAtUtc, int? accountId,
        CancellationToken ct = default)
    {
        var plan = await PlanAsync(planId, ct);
        amount = Math.Round(amount, 2);
        if (amount <= 0) throw new InstalmentPlanException("Amount must be above zero.");
        if (accountId is int aid && !await db.Accounts.AnyAsync(a => a.Id == aid, ct))
            throw new InstalmentPlanException($"Account {aid} doesn't exist.");
        await CheckFitsAsync(plan, amount, ct);

        var payment = new Transaction
        {
            OccurredAtUtc = occurredAtUtc, Amount = amount, Currency = plan.Currency,
            Merchant = $"{plan.PlanProvider} payment · {plan.Merchant}", Source = TransactionSource.Manual, AccountId = accountId
        };
        await FileAsPaymentAsync(payment, plan.Id, ct);
        db.Transactions.Add(payment);
        await db.SaveChangesAsync(ct);
        return payment;
    }

    /// <summary>A payment that isn't for a plan after all: it counts as ordinary spending again, uncategorised.</summary>
    public async Task<Transaction> UnlinkAsync(int paymentId, CancellationToken ct = default)
    {
        var payment = await db.Transactions.FirstOrDefaultAsync(t => t.Id == paymentId, ct)
                      ?? throw new InstalmentPlanException("That entry doesn't exist.");
        if (payment.PaysPlanId is null) return payment;
        payment.PaysPlanId = null;
        payment.CategoryId = null;
        payment.CategoryConfirmed = false;
        await db.SaveChangesAsync(ct);
        return payment;
    }

    /// <summary>
    /// A new charge whose wording names a provider ("ATOME*SG") is linked to that provider's open plan
    /// it fits: the one whose next payment is this amount, else the only open plan. Left alone when it
    /// could be more than one, or none. Call before SaveChanges; the charge may not be saved yet.
    /// </summary>
    public async Task<bool> AutoLinkAsync(Transaction charge, CancellationToken ct = default)
    {
        if (charge.IsIncome || charge.PaysPlanId is not null || charge.PlanProvider is not null || charge.Amount <= 0) return false;
        var provider = ProviderOf(charge.Merchant);
        if (provider is null) return false;

        var open = (await OpenAsync(ct))
            .Where(s => s.Purchase.PlanProvider == provider && s.Purchase.Currency == charge.Currency && charge.Amount <= s.Left + 0.01m)
            .ToList();
        var fits = open.Where(s => s.Next is { } n && Math.Abs(n.Owed - charge.Amount) <= 0.01m).ToList();
        var pick = fits.Count == 1 ? fits[0] : fits.Count == 0 && open.Count == 1 ? open[0] : null;
        if (pick is null) return false;

        await FileAsPaymentAsync(charge, pick.Purchase.Id, ct);
        return true;
    }

    private async Task FileAsPaymentAsync(Transaction payment, int planId, CancellationToken ct)
    {
        payment.PaysPlanId = planId;
        payment.CategoryId = (await db.Categories.AsNoTracking().SingleAsync(c => c.Name == Seed.InstalmentPayment, ct)).Id;
        payment.CategoryConfirmed = true;
    }

    /// <summary>
    /// Plans about to be deleted: their payments stay (the money did leave) but become uncategorised
    /// spending, so they're looked at again. Caller saves changes.
    /// </summary>
    public static async Task DetachPaymentsAsync(BudgetDbContext db, ICollection<int> planIds, CancellationToken ct = default)
    {
        if (planIds.Count == 0) return;
        var payments = await db.Transactions.Where(t => t.PaysPlanId != null && planIds.Contains(t.PaysPlanId.Value)).ToListAsync(ct);
        foreach (var p in payments.Where(p => !planIds.Contains(p.Id)))
        {
            p.PaysPlanId = null;
            p.CategoryId = null;
            p.CategoryConfirmed = false;
        }
    }

    private async Task CheckFitsAsync(Transaction plan, decimal amount, CancellationToken ct)
    {
        var left = Status(plan, (await PaymentsAsync(db, [plan.Id], ct)).GetValueOrDefault(plan.Id)).Left;
        if (amount > left + 0.01m)
            throw new InstalmentPlanException(left == 0
                ? "This plan is paid off."
                : $"Only {TransactionService.Money(left, plan.Currency)} is left to pay on this plan, less than {TransactionService.Money(amount, plan.Currency)}.");
    }

    private async Task<Transaction> PurchaseAsync(int id, CancellationToken ct)
    {
        var t = await db.Transactions.FirstOrDefaultAsync(x => x.Id == id, ct)
                ?? throw new InstalmentPlanException("That entry doesn't exist.");
        if (t.IsIncome) throw new InstalmentPlanException("Only spending can be paid in instalments.");
        if (t.Amount <= 0) throw new InstalmentPlanException("This entry has no amount yet.");
        if (t.PaysPlanId is not null) throw new InstalmentPlanException("This entry is a payment toward a plan.");
        if (t.PairId is not null) throw new InstalmentPlanException("A move between your own accounts can't be an instalment plan.");
        return t;
    }

    private async Task<Transaction> PlanAsync(int id, CancellationToken ct)
    {
        var plan = await db.Transactions.FirstOrDefaultAsync(x => x.Id == id, ct)
                   ?? throw new InstalmentPlanException("That plan doesn't exist.");
        if (!plan.IsPlan) throw new InstalmentPlanException("That entry isn't an instalment plan.");
        return plan;
    }

    private static decimal[] Split(decimal total, int n)
    {
        var each = Math.Floor(total / n * 100m) / 100m;
        var parts = Enumerable.Repeat(each, n).ToArray();
        parts[^1] = total - each * (n - 1);
        return parts;
    }

    /// <summary>Same day next month(s), or that month's last day when it's shorter.</summary>
    private static DateOnly AddMonths(DateOnly d, int months) => d.AddMonths(months);
}
