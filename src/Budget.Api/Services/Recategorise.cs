using Budget.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace Budget.Api.Services;

/// <summary>An entry as it was before a category tap.</summary>
public record CategoryUndoEntry(int Id, int? PreviousCategoryId, bool PreviousConfirmed);

/// <summary>A shop rule as it was before a category tap. PreviousCategoryId null: the tap made it, so undo deletes it.</summary>
public record CategoryUndoRule(string Pattern, int? PreviousCategoryId, int PreviousPriority, bool PreviousLearned);

/// <summary>
/// Everything one category tap changed, handed back to the app so it can undo it.
/// CategoryId is what the tap filed things under: undo only puts back what still sits there,
/// so a change made after the tap isn't overwritten.
/// </summary>
public record CategoryUndo(int CategoryId, List<CategoryUndoEntry> Entries, CategoryUndoRule? Rule);

public record RecategoriseResult(Transaction Transaction, string? LearnedPattern, int ReFiled, CategoryUndo Undo);

/// <summary>Filing an entry under a category (and teaching the shop rule), and taking that back.</summary>
public static class Recategorise
{
    /// <returns>Null when the entry doesn't exist.</returns>
    /// <exception cref="ArgumentException">The category doesn't exist.</exception>
    public static async Task<RecategoriseResult?> ApplyAsync(BudgetDbContext db, Categorizer categorizer, int id,
        int categoryId, bool learnRule, string? pattern, bool applyToSimilar, CancellationToken ct = default)
    {
        var t = await db.Transactions.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (t is null) return null;
        if (!await db.Categories.AnyAsync(c => c.Id == categoryId, ct))
            throw new ArgumentException($"Category {categoryId} doesn't exist.");

        var entries = new List<CategoryUndoEntry> { new(t.Id, t.CategoryId, t.CategoryConfirmed) };
        CategoryUndoRule? ruleUndo = null;

        t.CategoryId = categoryId;
        t.CategoryConfirmed = true;

        string? learned = null;
        var reFiled = 0;
        if (learnRule)
        {
            learned = MerchantText.Normalize(pattern ?? MerchantText.SuggestPattern(t.Merchant));
            if (learned.Length >= 3)
            {
                var before = await db.MerchantRules.AsNoTracking().FirstOrDefaultAsync(r => r.Pattern == learned, ct);
                ruleUndo = before is null
                    ? new CategoryUndoRule(learned, null, 0, false)
                    : new CategoryUndoRule(learned, before.CategoryId, before.Priority, before.LearnedFromUser);
                await categorizer.LearnAsync(learned, categoryId, ct);

                if (applyToSimilar)
                {
                    var others = await db.Transactions.Where(x => x.Id != id && !x.CategoryConfirmed && !x.IsIncome).ToListAsync(ct);
                    foreach (var o in others.Where(o => MerchantText.Normalize(o.Merchant).Contains(learned, StringComparison.Ordinal)))
                    {
                        if (o.CategoryId == categoryId) continue; // already there: nothing moved, nothing to undo
                        entries.Add(new CategoryUndoEntry(o.Id, o.CategoryId, o.CategoryConfirmed));
                        o.CategoryId = categoryId;
                        reFiled++;
                    }
                }
            }
            else learned = null; // too short to be a safe rule
        }

        await db.SaveChangesAsync(ct);
        return new RecategoriseResult(t, learned, reFiled, new CategoryUndo(categoryId, entries, ruleUndo));
    }

    /// <summary>Puts back what a tap changed. Entries or a rule changed again since are left alone.</summary>
    /// <returns>How many entries went back.</returns>
    public static async Task<int> UndoAsync(BudgetDbContext db, CategoryUndo undo, CancellationToken ct = default)
    {
        var ids = undo.Entries.Select(e => e.Id).ToList();
        var txs = await db.Transactions.Where(t => ids.Contains(t.Id)).ToDictionaryAsync(t => t.Id, ct);
        var restored = 0;
        foreach (var e in undo.Entries)
        {
            if (!txs.TryGetValue(e.Id, out var t) || t.CategoryId != undo.CategoryId) continue;
            // A category deleted since can't be put back: leave the entry for you to file again.
            if (e.PreviousCategoryId is int prev && !await db.Categories.AnyAsync(c => c.Id == prev, ct)) continue;
            t.CategoryId = e.PreviousCategoryId;
            t.CategoryConfirmed = e.PreviousConfirmed;
            restored++;
        }

        if (undo.Rule is { } r)
        {
            var rule = await db.MerchantRules.FirstOrDefaultAsync(x => x.Pattern == r.Pattern, ct);
            if (rule is not null && rule.CategoryId == undo.CategoryId)
            {
                if (r.PreviousCategoryId is int prev && await db.Categories.AnyAsync(c => c.Id == prev, ct))
                {
                    rule.CategoryId = prev;
                    rule.Priority = r.PreviousPriority;
                    rule.LearnedFromUser = r.PreviousLearned;
                }
                else db.MerchantRules.Remove(rule);
            }
        }

        await db.SaveChangesAsync(ct);
        return restored;
    }
}
