using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Budget.Web.Services;

// ---- Shapes returned by the server (kept in step with Budget.Api) ----

public record BucketStatus(string Bucket, decimal Budget, decimal Spent, decimal Remaining,
    decimal PercentUsed, string Status, decimal DailyAllowance);

public record CategoryTotal(int? CategoryId, string Category, string Bucket, decimal Total, int Count);

public record BudgetSummary(DateOnly PeriodStart, DateOnly PeriodEndExclusive, int DaysLeft, bool SalaryRecorded,
    decimal TakeHomeIncome, List<BucketStatus> Buckets, decimal UncategorisedSpend, int UncategorisedCount,
    decimal TotalSpent, decimal LeftToSpend, List<CategoryTotal> TopCategories);

public record TransactionDto(int Id, DateTimeOffset OccurredAt, decimal Amount, string Currency, bool IsIncome,
    string Merchant, string? Card, string? Notes, string Source, string? MergedSources,
    int? CategoryId, string? Category, string? Bucket, bool CategoryConfirmed, int? AccountId, string? Account,
    decimal? MyShare = null, string? SharedWith = null, decimal? Owed = null, decimal Repaid = 0, int? RepaysId = null,
    string? PlanProvider = null, int? PlanInstalments = null, DateOnly? PlanFirstDue = null, decimal? PlanFee = null,
    int PlanPaid = 0, decimal? PlanLeft = null, DateOnly? PlanNextDue = null, decimal? PlanNextAmount = null, int? PaysPlanId = null)
{
    /// <summary>What it costs you: your share of a bill you paid for others too, else all of it.</summary>
    public decimal Counted => MyShare ?? Amount;
    /// <summary>Bought on Atome, SPayLater or another pay-later plan.</summary>
    public bool IsPlan => PlanProvider is not null && PlanInstalments is > 0;
}

// ---- Buy now, pay later (Atome, SPayLater) ----
public record InstalmentDto(int Number, DateOnly Due, decimal Owed, decimal Counted, bool Paid);
public record PlanDto(TransactionDto Purchase, List<InstalmentDto> Schedule, int Paid, decimal PaidAmount, decimal Left,
    List<TransactionDto> Payments);
public record PlanList(decimal Left, decimal DueThisPeriod, List<PlanDto> Plans);

/// <summary>On money out of a bank account: the card it paid, if that side is in the app, and the card its wording points to.</summary>
public record CardPaymentDto(TransactionDto? OnCard, int? SuggestedAccountId);

public record OwedDto(TransactionDto Bill, decimal Owed, decimal Repaid);

public record OwedList(decimal Total, List<OwedDto> Bills);

public record AccountDto(int Id, string Name, string Kind, string Currency, decimal Balance,
    decimal AnchorBalance, DateTimeOffset BalanceAsOf, string? CardNames, bool IsArchived, DateTimeOffset? LastImportAt,
    int? StatementDay = null, string? Pocket = null);

// ---- Savings pockets and the Safety Fund ----

/// <summary>Type: "Main" | "Saving" | "Boost". Purpose: "SafetyFund" | "Travel" | "Other". Interest figures are estimates.</summary>
public record PocketDto(int AccountId, string Name, string Bank, string Type, string Purpose, decimal Balance, bool IsArchived,
    decimal InterestRatePct, decimal? BonusRatePct, decimal TotalRatePct,
    DateOnly? StartDate, int? TermMonths, DateOnly? MaturityDate, decimal? PromoCashback, decimal? GoalAmount,
    bool Locked, int? DaysToMaturity, decimal EarnedSoFar, decimal? InterestAtMaturity, decimal? TotalAtMaturity,
    decimal YearAtThisRate);

public record SafetyFundDto(string Currency, decimal EmergencyTarget, decimal? ParentsTarget, decimal Target,
    decimal Ready, decimal Locked, decimal Total, decimal PercentOfTarget,
    List<PocketDto> Safety, List<PocketDto> Travel, List<PocketDto> Other);

public record PocketSave(string Name, string? Bank, string Type, string Purpose, decimal InterestRatePct,
    decimal? BonusRatePct, DateOnly? StartDate, int? TermMonths, DateOnly? MaturityDate,
    decimal? PromoCashback, decimal? GoalAmount, decimal? OpeningBalance = null, int? FundFromAccountId = null,
    decimal? FundAmount = null, bool FundAlreadySaved = true);

/// <summary>Kind: "maturity" | "repeat".</summary>
public record ReminderDto(string Kind, string Text, DateOnly Due, int DaysLeft, bool Soon, int? ReminderId, int? AccountId);

public record PlannedDto(int Id, string Name, decimal Amount, int FromAccountId, string? From, int ToAccountId, string? To,
    DateOnly StartsOn, bool IsActive);

public record PlannedSave(string Name, decimal Amount, int FromAccountId, int ToAccountId, DateOnly StartsOn, bool IsActive = true);

public record PlannedItemDto(int Id, string Name, decimal Amount, string? From, string? To, bool Done, int? TransactionId, DateOnly? DoneOn);

public record PlannedPeriodDto(DateOnly PeriodStart, DateOnly PeriodEndExclusive, decimal Planned, decimal Done, List<PlannedItemDto> Items);

public record CardStatementDto(int AccountId, string Name, int StatementDay,
    DateOnly CycleStart, DateOnly ClosesOn, int DaysToClose, decimal ChargedSoFar, int Count,
    DateOnly LastCycleStart, DateOnly LastClosedOn, decimal LastCharged);

/// <summary>Cadence: "Monthly" | "Quarterly" | "Yearly". Status: "active" | "late" | "cancelled".</summary>
public record RecurringDto(string Pattern, string Name, string Cadence, string Currency,
    decimal Amount, decimal? PreviousAmount, decimal MonthlyCost, DateOnly FirstCharged, DateOnly LastCharged, int Count,
    DateOnly NextDue, int DaysToNext, string Status, string? Category, int? AccountId);

public record SubscriptionsDto(decimal MonthlyTotal, decimal YearlyTotal, decimal DueNext30Days, string Currency,
    List<RecurringDto> Items, int Dismissed);

/// <summary>Role: "user" | "assistant".</summary>
public record AskTurn(string Role, string Text);

/// <param name="Looked">What the assistant checked to answer, shown under it.</param>
/// <param name="Goals">Goals it suggests; saved only when the person taps Save.</param>
public record AskAnswer(string Answer, List<string> Looked, List<GoalDraft>? Goals = null);

/// <summary>Kind: "Limit" | "Save". A limit has a CategoryId, or a Bucket ("Needs" | "Wants").</summary>
public record GoalDraft(string Kind, string? Name, int? CategoryId, string? Bucket, decimal Amount, string? Reason,
    string? Category = null);

public record GoalPeriod(DateOnly Start, DateOnly EndExclusive, decimal Amount, bool Hit);

/// <summary>Status: Limit "ok" | "warning" | "over"; Save "ok" | "met".</summary>
public record GoalProgress(int Id, string Kind, string Name, int? CategoryId, string? Category, string? Bucket,
    decimal Amount, string? Reason, decimal SoFar, decimal PercentUsed, string Status, string Note, int DaysLeft,
    List<GoalPeriod> Recent);

public record AskStatus(bool Configured);

public record DismissedDto(int Id, string Pattern, decimal Amount, DateTime CreatedAtUtc);

public record AccountsSummary(decimal InAccounts, decimal OwedOnCards, decimal Net, string Currency,
    int UnassignedSinceOldest, List<AccountDto> Accounts, decimal OwedToYou = 0, decimal OwedOnPlans = 0);

public record ColumnMap(string? Date, List<string>? Description, string? Debit, string? Credit,
    string? Amount, string? Direction, string? Balance);

public record ImportPreviewRow(int Index, DateOnly Date, string Description, decimal Amount, bool IsCredit, decimal? Balance,
    string Status, int? MatchId, string? MatchText, bool SuggestSalary, string? Category);

public record ImportPreview(List<string> Headers, ColumnMap Columns, bool PositiveIsSpend, List<ImportPreviewRow> Rows,
    int SkippedLines, decimal? StatementBalance, DateOnly? StatementBalanceDate, decimal? AppBalanceThatDayAfterImport,
    string? Problem, string? Warning, bool NeedsPassword);

public record ImportRowIn(DateOnly Date, string Description, decimal Amount, bool IsCredit, bool IsSalary);

public record ImportResult(int Added, int Linked, int SalariesRecorded, decimal Balance, string Message, int BatchId);

public record ImportBatchView(int Id, DateTimeOffset CreatedAt, string? FileName, int Added, int Linked,
    bool ResetBalance, DateTimeOffset? UndoneAt, bool CanUndo);

public record CategoryDto(int Id, string Name, string Bucket, bool IsArchived);

public record SettingsDto(int PayDay, decimal NeedsPct, decimal WantsPct, decimal SavingsPct);

public record ProfileDto(DateOnly? BirthDate);

public record HoldingValue(int Id, string Symbol, string Name, string AssetClass, string? Platform,
    decimal Units, decimal AverageCost, string Currency, decimal FxToBase, decimal? LastPrice, DateTime? LastPriceAtUtc,
    decimal CostBase, decimal MarketValueBase, decimal UnrealisedPnlBase, decimal? UnrealisedPnlPct, bool PriceIsStale,
    bool AutoPrice, string? PriceError, string? ContributionMatch, decimal? ContributionAmount, int? ContributionAccountId,
    int ContributionCount, decimal ContributedBase, DateTimeOffset? LastContributionAtUtc, decimal NotInFiguresBase,
    decimal SalaryCpfNotInBalanceBase, bool HasPolicyTerms, decimal? SurrenderValueBase);

public record PriceRefreshResult(int Updated, int Failed, int Skipped, string Message);

public record AllocationSlice(string AssetClass, decimal ValueBase, decimal Percent);

public record PortfolioSummary(decimal TotalCostBase, decimal TotalValueBase, decimal UnrealisedPnlBase,
    decimal? UnrealisedPnlPct, List<AllocationSlice> Allocation, List<HoldingValue> Holdings);

public record CategoriseResult(TransactionDto Transaction, string? LearnedPattern, int ReFiled);

public record HoldingSave(string Symbol, string Name, string AssetClass, string? Platform,
    decimal Units, decimal AverageCost, string Currency, decimal? LastPrice, decimal? FxToBase,
    bool AutoPrice, string ContributionMatch, decimal? ContributionAmount, int? ContributionAccountId);

/// <summary>Until: "MinimumInvestmentPeriod" | "PremiumTerm" | null. Timing: "Monthly" | "PolicyYearEnd".
/// Base: "TotalAccount" | "AccumulationAccount". Adjustment: "None" | "PremiumsPaidLessWithdrawals".</summary>
public record YearRate(string Name, int FromYear, int? ToYear, decimal PercentPerYear, string? Until = null,
    decimal? CapPerYear = null, string Timing = "Monthly", string Base = "TotalAccount", string Adjustment = "None");

/// <summary>Kind: "Shortfall" | "Reduction".</summary>
public record PremiumCharge(string Name, string Kind, decimal PercentPerYear, int? AfterMissedMonths = null,
    int? FromYear = null, int? ToYear = null, string? Until = null);

public record FundShare(string Name, string Currency, decimal Percent);

public record PolicySchedule(List<decimal> StartUpBonusPercent, List<YearRate> InitialUnitsFees, List<YearRate> AccumulationUnitsFees,
    List<YearRate> AccountValueBonuses, List<decimal> EarlyEncashmentPercent, decimal FundChargePercent,
    decimal PartialWithdrawalChargePercent, List<FundShare> Funds, List<PremiumCharge>? PremiumCharges = null,
    string? WithdrawalChargeUntil = null, int? WithdrawalsFromMonth = null, decimal? TopUpChargePercent = null);

public record PolicyPlan(string Key, string Name, int InitialPeriodMonths, int MinimumInvestmentYears, int? PremiumTermYears,
    PolicySchedule Schedule);

public record PolicySetup(DateOnly CommencementDate, decimal MonthlyPremium, int InitialPeriodMonths, int MinimumInvestmentYears,
    PolicySchedule? Schedule, string? BankText, int? PremiumTermYears);

public record PolicyToday(DateOnly Date, int PolicyYear, decimal EarlyEncashmentPercent, int PremiumsDue, decimal PremiumsPaid,
    DateOnly NextYearStarts, decimal NextEarlyEncashmentPercent);

public record PolicyPosition(int ValuationId, DateOnly AsOf, int PolicyYear, decimal PremiumsPaid, decimal InitialUnits,
    decimal AccumulationUnits, decimal AccountValue, decimal EarlyEncashmentPercent, decimal EarlyEncashmentCharge,
    decimal SurrenderValue, decimal Gap);

public record PolicyView(int HoldingId, string Name, bool Configured, DateOnly? CommencementDate, decimal MonthlyPremium,
    int InitialPeriodMonths, int MinimumInvestmentYears, PolicySchedule Schedule, string? BankText, string? PlanName,
    PolicyToday? Today, List<PolicyPosition> Statements, int BankPremiumsFound, List<DateOnly> MissedPremiums,
    int? PremiumTermYears);

public record PolicyLine(int HoldingId, string Name, decimal MonthlyPremium, decimal PremiumsPaid, int PolicyYear,
    DateOnly? StatementDate, decimal? PremiumsPaidAtStatement, decimal? PolicyValue, decimal? SurrenderValue, decimal? Gap);

public record PoliciesTotal(decimal MonthlyPremium, decimal PremiumsPaid, decimal PolicyValue, decimal SurrenderValue,
    decimal Gap, int WithoutStatement, List<PolicyLine> Policies);

public record PolicySaved(PolicyView Policy, int ReFiled, int ConfirmedElsewhere, string? Category);

public record ProjectionYear(int Year, DateOnly EndsOn, decimal PremiumsPaid, decimal InitialUnits, decimal AccumulationUnits,
    decimal AccountValue, decimal EarlyEncashmentPercent, decimal SurrenderValue);

public record ProjectionView(decimal GrossReturnPercent, decimal NetReturnPercent, DateOnly? FromStatement, List<ProjectionYear> Years);

/// <summary>A problem worth showing to the person using the app, in plain words.</summary>
public class ApiException(string message) : Exception(message);

public class Api(HttpClient http)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private record ErrorBody(string? Message);

    // ---- Budget ----
    public Task<BudgetSummary> Summary(DateOnly? date = null) =>
        Get<BudgetSummary>("api/budget/summary" + (date is { } d ? "?date=" + Fmt.Iso(d) : ""));

    public Task<List<BudgetSummary>> History() => Get<List<BudgetSummary>>("api/budget/history?take=12");

    public Task<SettingsDto> Settings() => Get<SettingsDto>("api/settings");

    public Task SaveSettings(SettingsDto s) => Send(HttpMethod.Put, "api/settings", s);

    public Task<ProfileDto> Profile() => Get<ProfileDto>("api/profile");
    public Task SaveProfile(ProfileDto p) => Send(HttpMethod.Put, "api/profile", p);

    public Task RecordIncome(decimal amount, string kind, string? date, string? note, int? accountId, decimal? cpf = null) =>
        Send(HttpMethod.Post, "api/income", new { amount, kind, date, note, accountId, cpf });

    // ---- Transactions ----
    public Task<List<TransactionDto>> Transactions(string? filter, string? from, string? to, string? search, int? accountId = null)
    {
        var parts = new List<string> { "take=300" };
        if (accountId is int aid) parts.Add($"accountId={aid}");
        switch (filter)
        {
            case "sort": parts.Add("uncategorised=true"); break;
            case "shared": parts.Add("shared=true"); break;
            case "plans": parts.Add("plans=true"); break;
            case "needs" or "wants" or "savings" or "income": parts.Add($"bucket={filter}"); break;
        }
        if (!string.IsNullOrWhiteSpace(from)) parts.Add($"from={Uri.EscapeDataString(from)}");
        if (!string.IsNullOrWhiteSpace(to)) parts.Add($"to={Uri.EscapeDataString(to)}");
        if (!string.IsNullOrWhiteSpace(search)) parts.Add($"q={Uri.EscapeDataString(search.Trim())}");
        return Get<List<TransactionDto>>("api/transactions?" + string.Join('&', parts));
    }

    public Task AddSpend(decimal amount, string merchant, int? categoryId, string date, string? notes, int? accountId) =>
        Send(HttpMethod.Post, "api/transactions", new { amount, merchant, categoryId, date, notes, accountId });

    /// <summary>Fix an entry's amount, description or date (ISO with offset).</summary>
    public async Task<TransactionDto> UpdateTransaction(int id, decimal amount, string merchant, string date)
    {
        using var r = await Send(HttpMethod.Put, $"api/transactions/{id}", new { amount, merchant, date });
        return (await r.Content.ReadFromJsonAsync<TransactionDto>(Json))!;
    }

    /// <summary>accountId 0 takes the entry off its account.</summary>
    public async Task<TransactionDto> MoveToAccount(int id, int accountId)
    {
        using var r = await Send(HttpMethod.Put, $"api/transactions/{id}", new { accountId });
        return (await r.Content.ReadFromJsonAsync<TransactionDto>(Json))!;
    }

    public async Task<CategoriseResult> Categorise(int id, int categoryId, bool learnRule)
    {
        using var r = await Send(HttpMethod.Post, $"api/transactions/{id}/categorise",
            new { categoryId, learnRule, applyToSimilar = learnRule });
        return (await r.Content.ReadFromJsonAsync<CategoriseResult>(Json))!;
    }

    public Task<TransactionDto> Transaction(int id) => Get<TransactionDto>($"api/transactions/{id}");

    // ---- Paying for friends ----
    /// <summary>myShare null makes the bill all yours again.</summary>
    public async Task<TransactionDto> SetShare(int id, decimal? myShare, string? sharedWith)
    {
        using var r = await Send(HttpMethod.Put, $"api/transactions/{id}/share", new { myShare, sharedWith });
        return (await r.Content.ReadFromJsonAsync<TransactionDto>(Json))!;
    }

    /// <summary>Links money already in the app as a repayment of a bill.</summary>
    public Task<TransactionDto> LinkRepayment(int billId, int repaymentId) =>
        Post<TransactionDto>($"api/transactions/{billId}/repayments", new { repaymentId });

    /// <summary>Records a repayment that isn't in the app yet (date ISO with offset).</summary>
    public Task<TransactionDto> RecordRepayment(int billId, decimal amount, string date, int? accountId) =>
        Post<TransactionDto>($"api/transactions/{billId}/repayments", new { amount, date, accountId });

    public Task UnlinkRepayment(int repaymentId) => Send(HttpMethod.Delete, $"api/transactions/{repaymentId}/repays");

    public Task<TransactionDto> WriteOff(int billId) => Post<TransactionDto>($"api/transactions/{billId}/write-off", new { });

    /// <summary>Bills with money still owed back, the ones a repayment of <paramref name="amount"/> fits first.</summary>
    public Task<OwedList> Owed(decimal? amount = null) =>
        Get<OwedList>("api/owed" + (amount is { } a ? "?amount=" + a.ToString(System.Globalization.CultureInfo.InvariantCulture) : ""));

    // ---- Buy now, pay later ----
    /// <summary>firstDue yyyy-MM-dd, or null for the provider's usual first payment date.</summary>
    public async Task<TransactionDto> SetPlan(int id, string provider, int instalments, string? firstDue, decimal? fee)
    {
        using var r = await Send(HttpMethod.Put, $"api/transactions/{id}/plan", new { provider, instalments, firstDue, fee });
        return (await r.Content.ReadFromJsonAsync<TransactionDto>(Json))!;
    }

    public async Task<TransactionDto> ClearPlan(int id)
    {
        using var r = await Send(HttpMethod.Delete, $"api/transactions/{id}/plan");
        return (await r.Content.ReadFromJsonAsync<TransactionDto>(Json))!;
    }

    public Task<PlanDto> Plan(int id) => Get<PlanDto>($"api/transactions/{id}/plan");

    public Task<PlanList> Plans() => Get<PlanList>("api/plans");

    /// <summary>Links money out already in the app as a payment toward a plan.</summary>
    public Task<TransactionDto> LinkPlanPayment(int planId, int paymentId) =>
        Post<TransactionDto>($"api/transactions/{planId}/plan/payments", new { paymentId });

    /// <summary>Records a payment that isn't in the app yet (date ISO with offset).</summary>
    public Task<TransactionDto> RecordPlanPayment(int planId, decimal amount, string date, int? accountId) =>
        Post<TransactionDto>($"api/transactions/{planId}/plan/payments", new { amount, date, accountId });

    public Task UnlinkPlanPayment(int paymentId) => Send(HttpMethod.Delete, $"api/transactions/{paymentId}/pays-plan");

    public Task<CardPaymentDto> CardPayment(int id) => Get<CardPaymentDto>($"api/transactions/{id}/card-payment");

    /// <summary>Logs a payment out of the bank as paying off a card.</summary>
    public Task<CardPaymentDto> PayCard(int id, int cardAccountId) =>
        Post<CardPaymentDto>($"api/transactions/{id}/card-payment", new { accountId = cardAccountId });

    public Task DeleteTransaction(int id) => Send(HttpMethod.Delete, $"api/transactions/{id}");

    public async Task<byte[]> ExportCsv()
    {
        using var r = await Send(HttpMethod.Get, "api/export/transactions.csv");
        return await r.Content.ReadAsByteArrayAsync();
    }

    // ---- Accounts ----
    public Task<AccountsSummary> Accounts(bool archived = false) =>
        Get<AccountsSummary>("api/accounts" + (archived ? "?archived=true" : ""));

    public Task AddAccount(string name, string kind, decimal balance, string? cardNames, int? statementDay = null) =>
        Send(HttpMethod.Post, "api/accounts", new { name, kind, balance, cardNames, statementDay });

    /// <param name="statementDay">Null leaves it; 0 stops tracking.</param>
    public Task UpdateAccount(int id, string? name, string? kind, string? cardNames, bool? isArchived, int? statementDay = null) =>
        Send(HttpMethod.Put, $"api/accounts/{id}", new { name, kind, cardNames, isArchived, statementDay });

    public Task<List<CardStatementDto>> CardStatements() => Get<List<CardStatementDto>>("api/accounts/statements");

    // ---- Ask (AI helper) ----
    public Task<AskStatus> AskStatus() => Get<AskStatus>("api/ask/status");

    public Task<AskAnswer> Ask(string question, List<AskTurn> history) =>
        Post<AskAnswer>("api/ask", new { question, history });

    // ---- Goals ----
    public Task<List<GoalProgress>> Goals() => Get<List<GoalProgress>>("api/goals");

    public Task<List<GoalProgress>> AddGoal(GoalDraft goal) => Post<List<GoalProgress>>("api/goals", goal);

    public async Task<List<GoalProgress>> UpdateGoal(int id, decimal amount, string? name)
    {
        using var r = await Send(HttpMethod.Put, $"api/goals/{id}", new { amount, name });
        return (await r.Content.ReadFromJsonAsync<List<GoalProgress>>(Json))!;
    }

    public async Task DeleteGoal(int id)
    {
        using var _ = await Send(HttpMethod.Delete, $"api/goals/{id}");
    }

    // ---- Subscriptions ----
    public Task<SubscriptionsDto> Subscriptions() => Get<SubscriptionsDto>("api/subscriptions");

    /// <summary>"Not a subscription": stops offering this merchant at about this amount.</summary>
    public Task<SubscriptionsDto> DismissSubscription(string pattern, decimal amount) =>
        Post<SubscriptionsDto>("api/subscriptions/dismiss", new { pattern, amount });

    public Task<List<DismissedDto>> DismissedSubscriptions() => Get<List<DismissedDto>>("api/subscriptions/dismissed");

    public Task RestoreSubscription(int id) => Send(HttpMethod.Delete, $"api/subscriptions/dismissed/{id}");

    /// <summary>"The bank shows this now" — the balance counts on from here.</summary>
    public Task SetBalance(int id, decimal balance) =>
        Send(HttpMethod.Put, $"api/accounts/{id}/balance", new { balance });

    public Task DeleteAccount(int id) => Send(HttpMethod.Delete, $"api/accounts/{id}");

    public Task<ImportPreview> PreviewImport(int id, string csv, bool? positiveIsSpend, ColumnMap? columns) =>
        Post<ImportPreview>($"api/accounts/{id}/import/preview", new { csv, positiveIsSpend, columns });

    public Task<ImportPreview> PreviewPdf(int id, string pdfBase64, string? password, bool? positiveIsSpend) =>
        Post<ImportPreview>($"api/accounts/{id}/import/preview", new { pdf = pdfBase64, password, positiveIsSpend });

    public Task<ImportPreview> PreviewExcel(int id, string excelBase64, string? password, bool? positiveIsSpend, ColumnMap? columns) =>
        Post<ImportPreview>($"api/accounts/{id}/import/preview", new { excel = excelBase64, password, positiveIsSpend, columns });

    public Task<ImportResult> CommitImport(int id, List<ImportRowIn> add, List<int> link, decimal? statementBalance,
        DateOnly? statementBalanceDate, string? fileName) =>
        Post<ImportResult>($"api/accounts/{id}/import", new { add, link, statementBalance, statementBalanceDate, fileName });

    public Task<List<ImportBatchView>> Imports(int id) => Get<List<ImportBatchView>>($"api/accounts/{id}/imports");

    public async Task<ImportResult> UndoImport(int id, int batchId)
    {
        using var r = await Send(HttpMethod.Delete, $"api/accounts/{id}/imports/{batchId}");
        return (await r.Content.ReadFromJsonAsync<ImportResult>(Json))!;
    }

    // ---- Categories ----
    public Task<List<CategoryDto>> Categories() => Get<List<CategoryDto>>("api/categories");

    public Task AddCategory(string name, string bucket) =>
        Send(HttpMethod.Post, "api/categories", new { name, bucket });

    public Task MoveCategory(CategoryDto c, string bucket) =>
        Send(HttpMethod.Put, $"api/categories/{c.Id}", new { name = c.Name, bucket });

    // ---- Investments ----
    public Task<PortfolioSummary> Portfolio() => Get<PortfolioSummary>("api/holdings");

    public Task SaveHolding(int? id, HoldingSave h) =>
        id is null ? Send(HttpMethod.Post, "api/holdings", h) : Send(HttpMethod.Put, $"api/holdings/{id}", h);

    public Task DeleteHolding(int id) => Send(HttpMethod.Delete, $"api/holdings/{id}");

    // ---- Insurance plans (ILP) ----
    public Task<List<PolicyPlan>> PolicyPlans() => Get<List<PolicyPlan>>("api/policy-plans");

    public Task<PoliciesTotal> Policies() => Get<PoliciesTotal>("api/policies");

    public Task<PolicyView> Policy(int id) => Get<PolicyView>($"api/holdings/{id}/policy");

    public async Task<PolicySaved> SavePolicy(int id, PolicySetup setup)
    {
        using var r = await Send(HttpMethod.Put, $"api/holdings/{id}/policy", setup);
        return (await r.Content.ReadFromJsonAsync<PolicySaved>(Json))!;
    }

    public Task<PolicyView> AddStatement(int id, DateOnly asOf, decimal initialUnits, decimal accumulationUnits) =>
        Post<PolicyView>($"api/holdings/{id}/policy/valuations", new { asOf, initialUnits, accumulationUnits });

    public async Task<PolicyView> DeleteStatement(int id, int valuationId)
    {
        using var r = await Send(HttpMethod.Delete, $"api/holdings/{id}/policy/valuations/{valuationId}");
        return (await r.Content.ReadFromJsonAsync<PolicyView>(Json))!;
    }

    /// <summary>One projection per gross return rate; fromLatest starts at the newest statement.</summary>
    public Task<List<ProjectionView>> Projection(int id, IEnumerable<decimal> rates, bool fromLatest) =>
        Get<List<ProjectionView>>($"api/holdings/{id}/policy/projection?" + string.Join('&',
            rates.Select(r => "rate=" + r.ToString(System.Globalization.CultureInfo.InvariantCulture))
                .Append(fromLatest ? "from=latest" : "from=start")));

    /// <summary>Fetches prices that are due (all of them when forced) and exchange rates.</summary>
    public Task<PriceRefreshResult> RefreshPrices(bool force) =>
        Post<PriceRefreshResult>("api/holdings/refresh" + (force ? "?force=true" : ""), new { });

    /// <summary>Checks a key before it is saved on the phone.</summary>
    public async Task<bool> KeyWorks(string key)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, "api/settings");
        req.Headers.TryAddWithoutValidation(ApiKeyHandler.Header, key);
        try
        {
            using var r = await http.SendAsync(req);
            if (r.StatusCode == HttpStatusCode.Unauthorized) return false;
            if (r.IsSuccessStatusCode) return true;
            throw new ApiException($"The server answered with an error ({(int)r.StatusCode}). Try again in a minute.");
        }
        catch (HttpRequestException)
        {
            throw new ApiException("Can't reach the server. Check your connection and try again.");
        }
    }

    // ---- Savings pockets and the Safety Fund ----
    public Task<SafetyFundDto> SafetyFund() => Get<SafetyFundDto>("api/savings");

    public async Task<SafetyFundDto> SaveTargets(decimal emergencyTarget, decimal? parentsTarget)
    {
        using var r = await Send(HttpMethod.Put, "api/savings/targets", new { emergencyTarget, parentsTarget });
        return (await r.Content.ReadFromJsonAsync<SafetyFundDto>(Json))!;
    }

    public Task<PocketDto> AddPocket(PocketSave p) => Post<PocketDto>("api/savings/pockets", p);

    public async Task<PocketDto> UpdatePocket(int accountId, PocketSave p)
    {
        using var r = await Send(HttpMethod.Put, $"api/savings/pockets/{accountId}", p);
        return (await r.Content.ReadFromJsonAsync<PocketDto>(Json))!;
    }

    public Task MoveMoney(int fromAccountId, int toAccountId, decimal amount, DateOnly? date, bool alreadySaved, string? note) =>
        Send(HttpMethod.Post, "api/savings/transfers", new { fromAccountId, toAccountId, amount, date, alreadySaved, note });

    public Task<List<PlannedDto>> Planned() => Get<List<PlannedDto>>("api/savings/planned");

    public Task<List<PlannedDto>> AddPlanned(PlannedSave p) => Post<List<PlannedDto>>("api/savings/planned", p);

    public async Task<List<PlannedDto>> UpdatePlanned(int id, PlannedSave p)
    {
        using var r = await Send(HttpMethod.Put, $"api/savings/planned/{id}", p);
        return (await r.Content.ReadFromJsonAsync<List<PlannedDto>>(Json))!;
    }

    public Task DeletePlanned(int id) => Send(HttpMethod.Delete, $"api/savings/planned/{id}");

    public Task<PlannedPeriodDto> PlannedFor(DateOnly date) =>
        Get<PlannedPeriodDto>($"api/savings/planned/period?date={Fmt.Iso(date)}");

    public Task<PlannedPeriodDto> Tick(int id, DateOnly periodDate) =>
        Post<PlannedPeriodDto>($"api/savings/planned/{id}/tick", new { periodDate });

    public async Task<PlannedPeriodDto> Untick(int id, DateOnly periodDate)
    {
        using var r = await Send(HttpMethod.Delete, $"api/savings/planned/{id}/tick?date={Fmt.Iso(periodDate)}");
        return (await r.Content.ReadFromJsonAsync<PlannedPeriodDto>(Json))!;
    }

    public Task<List<ReminderDto>> Reminders() => Get<List<ReminderDto>>("api/savings/reminders");

    public Task<List<ReminderDto>> ReminderDone(int id) => Post<List<ReminderDto>>($"api/savings/reminders/{id}/done", new { });

    // ---- Income tax ----
    public Task<TaxView> Tax(int year) => Get<TaxView>($"api/tax?year={year}");

    public async Task<TaxView> SaveTax(int year, TaxPlanDto plan)
    {
        using var r = await Send(HttpMethod.Put, $"api/tax/{year}", plan);
        return (await r.Content.ReadFromJsonAsync<TaxView>(Json))!;
    }

    // ---- Plumbing ----
    private async Task<T> Get<T>(string url)
    {
        using var r = await Send(HttpMethod.Get, url);
        return (await r.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private async Task<T> Post<T>(string url, object body)
    {
        using var r = await Send(HttpMethod.Post, url, body);
        return (await r.Content.ReadFromJsonAsync<T>(Json))!;
    }

    private async Task<HttpResponseMessage> Send(HttpMethod method, string url, object? body = null)
    {
        HttpResponseMessage r;
        try
        {
            var req = new HttpRequestMessage(method, url);
            if (body is not null) req.Content = JsonContent.Create(body, body.GetType(), options: Json);
            r = await http.SendAsync(req);
        }
        catch (HttpRequestException)
        {
            throw new ApiException("Can't reach the server. Check your connection and try again.");
        }

        if (r.IsSuccessStatusCode) return r;

        using (r)
        {
            if (r.StatusCode == HttpStatusCode.Unauthorized)
                throw new ApiException("The saved key was rejected. Enter it again.");

            string? message = null;
            try { message = (await r.Content.ReadFromJsonAsync<ErrorBody>(Json))?.Message; }
            catch (JsonException) { /* not a JSON error body */ }
            throw new ApiException(message ?? $"That didn't work ({(int)r.StatusCode}). Try again.");
        }
    }
}
