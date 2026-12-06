using Budget.Api.Data;
using Budget.Api.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace Budget.Tests;

public sealed class RecategoriseUndoTests : IDisposable
{
    private readonly SqliteConnection _conn = new("Data Source=:memory:");
    private readonly BudgetDbContext _db;
    private readonly Categorizer _categorizer;

    public RecategoriseUndoTests()
    {
        _conn.Open();
        _db = new BudgetDbContext(new DbContextOptionsBuilder<BudgetDbContext>().UseSqlite(_conn).Options);
        _db.Database.EnsureCreated();
        Seed.EnsureSeededAsync(_db).GetAwaiter().GetResult();
        _categorizer = new Categorizer(_db);
    }

    public void Dispose()
    {
        _db.Dispose();
        _conn.Dispose();
    }

    private Task<int> CategoryAsync(string name) => _db.Categories.Where(c => c.Name == name).Select(c => c.Id).SingleAsync();

    private async Task<Transaction> SpendAsync(string merchant, int? categoryId, bool confirmed)
    {
        var t = new Transaction { OccurredAtUtc = new DateTime(2026, 11, 3, 4, 0, 0, DateTimeKind.Utc), Amount = 12m,
            Merchant = merchant, CategoryId = categoryId, CategoryConfirmed = confirmed };
        _db.Transactions.Add(t);
        await _db.SaveChangesAsync();
        return t;
    }

    private async Task<Transaction> ReloadAsync(int id) => await _db.Transactions.AsNoTracking().SingleAsync(t => t.Id == id);

    [Fact]
    public async Task Undo_puts_back_the_entry_the_similar_ones_and_removes_a_new_rule()
    {
        var shopping = await CategoryAsync("Shopping");
        var groceries = await CategoryAsync("Groceries");
        var tapped = await SpendAsync("KOPI CORNER TAMPINES", shopping, confirmed: false);
        var similar = await SpendAsync("KOPI CORNER BEDOK", shopping, confirmed: false);
        var unfiled = await SpendAsync("KOPI CORNER JURONG", null, confirmed: false);

        var r = await Recategorise.ApplyAsync(_db, _categorizer, tapped.Id, groceries, true, null, true);
        Assert.Equal(2, r!.ReFiled);
        Assert.True(await _db.MerchantRules.AnyAsync(x => x.Pattern == "KOPI CORNER"));

        var restored = await Recategorise.UndoAsync(_db, r.Undo);
        _db.ChangeTracker.Clear();

        Assert.Equal(3, restored);
        var a = await ReloadAsync(tapped.Id);
        Assert.Equal(shopping, a.CategoryId);
        Assert.False(a.CategoryConfirmed);
        Assert.Equal(shopping, (await ReloadAsync(similar.Id)).CategoryId);
        Assert.Null((await ReloadAsync(unfiled.Id)).CategoryId);
        Assert.False(await _db.MerchantRules.AnyAsync(x => x.Pattern == "KOPI CORNER"));
    }

    [Fact]
    public async Task Undo_puts_an_existing_rule_back_as_it_was()
    {
        var dining = await CategoryAsync("Dining & Food Delivery");
        var groceries = await CategoryAsync("Groceries");
        var before = await _db.MerchantRules.AsNoTracking().SingleAsync(x => x.Pattern == "FOODPANDA");
        var tapped = await SpendAsync("FOODPANDA", dining, confirmed: false);

        var r = await Recategorise.ApplyAsync(_db, _categorizer, tapped.Id, groceries, true, null, true);
        await Recategorise.UndoAsync(_db, r!.Undo);
        _db.ChangeTracker.Clear();

        var after = await _db.MerchantRules.AsNoTracking().SingleAsync(x => x.Pattern == "FOODPANDA");
        Assert.Equal(dining, after.CategoryId);
        Assert.Equal(before.Priority, after.Priority);
        Assert.Equal(before.LearnedFromUser, after.LearnedFromUser);
    }

    [Fact]
    public async Task Undo_leaves_an_entry_that_was_changed_again_since()
    {
        var shopping = await CategoryAsync("Shopping");
        var groceries = await CategoryAsync("Groceries");
        var travel = await CategoryAsync("Travel");
        var tapped = await SpendAsync("HOLIDAY BOOKINGS", shopping, confirmed: false);

        var first = await Recategorise.ApplyAsync(_db, _categorizer, tapped.Id, groceries, false, null, false);
        await Recategorise.ApplyAsync(_db, _categorizer, tapped.Id, travel, false, null, false);

        Assert.Equal(0, await Recategorise.UndoAsync(_db, first!.Undo));
        _db.ChangeTracker.Clear();
        Assert.Equal(travel, (await ReloadAsync(tapped.Id)).CategoryId);
    }
}
