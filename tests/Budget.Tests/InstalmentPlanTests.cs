using Budget.Api.Data;
using Budget.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Budget.Tests;

public sealed class InstalmentPlanTests : IDisposable
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly BudgetDbContext _db;
    private readonly BudgetService _budgets;
    private readonly AccountService _accounts;
    private readonly TransactionService _tx;
    private readonly InstalmentPlans _plans;
    private readonly Clock _clock = new(new ConfigurationBuilder().Build());

    public InstalmentPlanTests()
    {
        _conn.Open();
        _db = new BudgetDbContext(new DbContextOptionsBuilder<BudgetDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        Seed.EnsureSeededAsync(_db).GetAwaiter().GetResult();
        var categorizer = new Categorizer(_db);
        _budgets = new BudgetService(_db, _clock);
        _tx = new TransactionService(_db, categorizer, _budgets, _clock);
        _accounts = new AccountService(_db, categorizer, _budgets, _tx, _clock);
        _plans = new InstalmentPlans(_db, _clock);
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private DateTime Local(int month, int day) => _clock.LocalDateStartToUtc(new DateOnly(2026, month, day)).AddHours(12);

    private async Task<Transaction> BuyAsync(decimal amount, int month, int day, int? accountId = null, string merchant = "Uniqlo Orchard")
    {
        var shopping = await _db.Categories.SingleAsync(c => c.Name == "Shopping");
        var t = new Transaction
        {
            OccurredAtUtc = Local(month, day), Amount = amount, Merchant = merchant,
            CategoryId = shopping.Id, CategoryConfirmed = true, AccountId = accountId
        };
        _db.Transactions.Add(t);
        await _db.SaveChangesAsync();
        return t;
    }

    private async Task<Account> CardAsync()
    {
        var a = new Account { Name = "UOB One", Kind = AccountKind.CreditCard, AnchorBalance = 0, BalanceAsOfUtc = Local(1, 1), CardNames = "UOB One" };
        _db.Accounts.Add(a);
        await _db.SaveChangesAsync();
        return a;
    }

    [Fact]
    public void Schedule_splits_to_the_cent_and_the_last_payment_takes_the_rounding()
    {
        var t = new Transaction
        {
            Amount = 100m, PlanProvider = InstalmentPlans.Atome, PlanInstalments = 3, PlanFirstDue = new DateOnly(2026, 1, 31)
        };
        var s = InstalmentPlans.Schedule(t);

        Assert.Equal([33.33m, 33.33m, 33.34m], s.Select(i => i.Owed));
        Assert.Equal(100m, s.Sum(i => i.Owed));
        // A month apart from the first; a short month uses its last day, and the next goes back to the 31st.
        Assert.Equal([new DateOnly(2026, 1, 31), new DateOnly(2026, 2, 28), new DateOnly(2026, 3, 31)], s.Select(i => i.Due));
    }

    [Fact]
    public void Fees_are_spread_over_the_payments_and_a_shared_bill_counts_only_your_share()
    {
        var t = new Transaction
        {
            Amount = 300m, MyShare = 150m, PlanFee = 6m,
            PlanProvider = InstalmentPlans.SPayLater, PlanInstalments = 3, PlanFirstDue = new DateOnly(2026, 2, 10)
        };
        var s = InstalmentPlans.Schedule(t);

        Assert.Equal(306m, s.Sum(i => i.Owed));    // the provider is paid the whole price plus fees
        Assert.Equal(156m, s.Sum(i => i.Counted)); // your share plus the fee counts toward your budget
    }

    [Fact]
    public void Atome_starts_at_checkout_and_SPayLater_a_month_later()
    {
        var bought = new DateOnly(2026, 3, 15);
        Assert.Equal(bought, InstalmentPlans.DefaultFirstDue(InstalmentPlans.Atome, bought));
        Assert.Equal(new DateOnly(2026, 4, 15), InstalmentPlans.DefaultFirstDue(InstalmentPlans.SPayLater, bought));
    }

    [Theory]
    [InlineData("ATOME*SG 123", InstalmentPlans.Atome)]
    [InlineData("SPAYLATER SINGAPORE", InstalmentPlans.SPayLater)]
    [InlineData("Shopee PayLater repayment", InstalmentPlans.SPayLater)]
    [InlineData("SHOPEE SINGAPORE", null)]
    [InlineData("Uniqlo", null)]
    public void Payment_wording_names_the_provider(string merchant, string? provider) =>
        Assert.Equal(provider, InstalmentPlans.ProviderOf(merchant));

    [Fact]
    public async Task Budget_counts_each_instalment_in_the_pay_period_it_is_due()
    {
        // Pay periods run 25th to 25th.
        await _budgets.RecordSalaryAsync(4000m, Local(1, 25), null);
        await _budgets.RecordSalaryAsync(4000m, Local(2, 25), null);
        await _budgets.RecordSalaryAsync(4000m, Local(3, 25), null);
        var buy = await BuyAsync(300m, 2, 1);
        await _plans.SetAsync(buy.Id, "atome", 3, null, null); // due 1 Feb, 1 Mar, 1 Apr

        var jan = await _budgets.SummaryAsync(new DateOnly(2026, 2, 1));
        var feb = await _budgets.SummaryAsync(new DateOnly(2026, 3, 1));
        var mar = await _budgets.SummaryAsync(new DateOnly(2026, 4, 1));

        Assert.Equal(100m, jan.TotalSpent);
        Assert.Equal(100m, feb.TotalSpent);
        Assert.Equal(100m, mar.TotalSpent);
        Assert.Equal(100m, jan.Buckets.Single(b => b.Bucket == "Wants").Spent);
        Assert.Equal("Shopping", jan.TopCategories.Single().Category);
    }

    [Fact]
    public async Task Marking_a_plan_takes_the_purchase_off_its_account_and_out_of_the_unfiled_count()
    {
        var card = await CardAsync();
        var buy = await BuyAsync(300m, 2, 1, card.Id);
        await _plans.SetAsync(buy.Id, InstalmentPlans.Atome, 3, null, null);

        var summary = await _accounts.SummaryAsync(false);
        Assert.Null((await _db.Transactions.FindAsync(buy.Id))!.AccountId);
        Assert.Equal(0m, summary.OwedOnCards);
        Assert.Equal(0, summary.UnassignedSinceOldest);
        Assert.Equal(300m, summary.OwedOnPlans);
        Assert.Equal(-300m, summary.Net);
    }

    [Fact]
    public async Task An_Atome_charge_on_the_card_pays_the_plan_and_is_not_counted_twice()
    {
        await _budgets.RecordSalaryAsync(4000m, Local(1, 25), null);
        var card = await CardAsync();
        var buy = await BuyAsync(300m, 2, 1);
        await _plans.SetAsync(buy.Id, InstalmentPlans.Atome, 3, null, null);

        var result = await _tx.IngestSpendAsync(100m, "SGD", "ATOME*SG", "UOB One", Local(2, 1).AddHours(1),
            TransactionSource.EmailAlert, null);

        Assert.Equal(buy.Id, result.Transaction.PaysPlanId);
        Assert.Equal(Seed.InstalmentPayment, result.Transaction.Category?.Name);
        Assert.Equal(card.Id, result.Transaction.AccountId);
        Assert.Equal(100m, (await _budgets.SummaryAsync(new DateOnly(2026, 2, 1))).TotalSpent);

        var summary = await _accounts.SummaryAsync(false);
        Assert.Equal(100m, summary.OwedOnCards);
        Assert.Equal(200m, summary.OwedOnPlans);

        var open = Assert.Single(await _plans.OpenAsync());
        Assert.Equal(1, open.Paid);
        Assert.Equal(new DateOnly(2026, 3, 1), open.Next!.Due);
    }

    [Fact]
    public async Task A_charge_that_could_be_either_of_two_plans_is_left_alone()
    {
        var a = await BuyAsync(300m, 2, 1);
        var b = await BuyAsync(300m, 2, 2, merchant: "Courts");
        await _plans.SetAsync(a.Id, InstalmentPlans.Atome, 3, null, null);
        await _plans.SetAsync(b.Id, InstalmentPlans.Atome, 3, null, null);

        var result = await _tx.IngestSpendAsync(100m, "SGD", "ATOME*SG", null, Local(2, 3), TransactionSource.EmailAlert, null);
        Assert.Null(result.Transaction.PaysPlanId);

        // Picked by hand instead.
        var linked = await _plans.LinkAsync(b.Id, result.Transaction.Id);
        Assert.Equal(b.Id, linked.PaysPlanId);
    }

    [Fact]
    public async Task A_payment_bigger_than_what_is_left_is_refused()
    {
        var buy = await BuyAsync(90m, 2, 1);
        await _plans.SetAsync(buy.Id, InstalmentPlans.SPayLater, 3, null, null);
        await _plans.RecordAsync(buy.Id, 60m, Local(3, 1), null);

        var e = await Assert.ThrowsAsync<InstalmentPlanException>(() => _plans.RecordAsync(buy.Id, 31m, Local(4, 1), null));
        Assert.Contains("S$30.00", e.Message);

        await _plans.RecordAsync(buy.Id, 30m, Local(4, 1), null);
        Assert.Empty(await _plans.OpenAsync());
    }

    [Fact]
    public async Task A_plan_with_payments_cant_be_unmarked_and_deleting_it_frees_them()
    {
        var buy = await BuyAsync(300m, 2, 1);
        await _plans.SetAsync(buy.Id, InstalmentPlans.Atome, 3, null, null);
        var pay = await _plans.RecordAsync(buy.Id, 100m, Local(2, 1), null);

        await Assert.ThrowsAsync<InstalmentPlanException>(() => _plans.ClearAsync(buy.Id));

        await InstalmentPlans.DetachPaymentsAsync(_db, [buy.Id]);
        _db.Transactions.Remove(buy);
        await _db.SaveChangesAsync();

        var left = await _db.Transactions.FindAsync(pay.Id);
        Assert.Null(left!.PaysPlanId);
        Assert.Null(left.CategoryId); // back as spending to look at
    }

    [Fact]
    public async Task Unmarking_counts_the_whole_purchase_in_the_period_it_was_bought_again()
    {
        await _budgets.RecordSalaryAsync(4000m, Local(1, 25), null);
        var buy = await BuyAsync(300m, 2, 1);
        await _plans.SetAsync(buy.Id, InstalmentPlans.SPayLater, 3, null, null); // first due 1 Mar: next period

        Assert.Equal(0m, (await _budgets.SummaryAsync(new DateOnly(2026, 2, 1))).TotalSpent);
        await _plans.ClearAsync(buy.Id);
        Assert.Equal(300m, (await _budgets.SummaryAsync(new DateOnly(2026, 2, 1))).TotalSpent);
    }

    [Fact]
    public async Task First_payment_before_the_purchase_is_refused()
    {
        var buy = await BuyAsync(300m, 2, 10);
        await Assert.ThrowsAsync<InstalmentPlanException>(() =>
            _plans.SetAsync(buy.Id, InstalmentPlans.Atome, 3, new DateOnly(2026, 2, 9), null));
    }
}
