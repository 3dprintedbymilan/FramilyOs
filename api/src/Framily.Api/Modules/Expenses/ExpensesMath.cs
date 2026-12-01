namespace Framily.Api.Modules.Expenses;

public static class ExpenseCurrencies
{
    private static readonly Dictionary<string, int> Exponents = new(StringComparer.Ordinal)
    {
        ["EUR"] = 2,
        ["USD"] = 2,
        ["GBP"] = 2,
        ["CHF"] = 2,
        ["SEK"] = 2,
        ["NOK"] = 2,
        ["DKK"] = 2,
        ["PLN"] = 2,
        ["CZK"] = 2,
        ["CAD"] = 2,
        ["AUD"] = 2,
        ["JPY"] = 0,
    };

    public static IReadOnlyCollection<string> Codes => Exponents.Keys;

    public static bool TryGetExponent(string? code, out int exponent)
    {
        exponent = 0;
        return code is not null && Exponents.TryGetValue(code, out exponent);
    }
}

public static class ExpenseOrdering
{
    public static int CompareUsers(Guid left, Guid right) =>
        string.CompareOrdinal(left.ToString(), right.ToString());

    public static readonly IComparer<Guid> Users = Comparer<Guid>.Create(CompareUsers);
}

public sealed record ShareAllocation(Guid UserId, long AmountMinor, int? PercentBasisPoints);

public static class ExpenseSplitter
{
    public const int FullBasisPoints = 10_000;

    public static IReadOnlyList<ShareAllocation> Equal(long total, IReadOnlyCollection<Guid> users)
    {
        RequireTotal(total);
        var ordered = Distinct(users);
        var count = ordered.Count;
        var baseShare = total / count;
        var remainder = total - baseShare * count;
        var result = new List<ShareAllocation>(count);
        for (var index = 0; index < count; index++)
        {
            result.Add(new ShareAllocation(ordered[index], baseShare + (index < remainder ? 1 : 0), null));
        }

        return result;
    }

    public static IReadOnlyList<ShareAllocation> Percentage(long total, IReadOnlyCollection<(Guid UserId, int BasisPoints)> participants)
    {
        RequireTotal(total);
        var ordered = participants.OrderBy(participant => participant.UserId, ExpenseOrdering.Users).ToList();
        if (ordered.Count == 0 || ordered.Select(participant => participant.UserId).Distinct().Count() != ordered.Count)
        {
            throw new ArgumentException("Participants must be distinct and not empty.", nameof(participants));
        }

        if (ordered.Any(participant => participant.BasisPoints is < 1 or > FullBasisPoints) || ordered.Sum(participant => (long)participant.BasisPoints) != FullBasisPoints)
        {
            throw new ArgumentException("Basis points must be 1..10000 each and sum to 10000.", nameof(participants));
        }

        var floors = new long[ordered.Count];
        var remainders = new long[ordered.Count];
        long allocated = 0;
        for (var index = 0; index < ordered.Count; index++)
        {
            var product = total * ordered[index].BasisPoints;
            floors[index] = product / FullBasisPoints;
            remainders[index] = product % FullBasisPoints;
            allocated += floors[index];
        }

        var leftover = total - allocated;
        var order = Enumerable.Range(0, ordered.Count)
            .OrderByDescending(index => remainders[index])
            .ThenBy(index => index)
            .Take((int)leftover);
        foreach (var index in order)
        {
            floors[index]++;
        }

        return ordered.Select((participant, index) => new ShareAllocation(participant.UserId, floors[index], participant.BasisPoints)).ToList();
    }

    public static IReadOnlyList<ShareAllocation> Exact(long total, IReadOnlyCollection<(Guid UserId, long AmountMinor)> participants)
    {
        RequireTotal(total);
        var ordered = participants.OrderBy(participant => participant.UserId, ExpenseOrdering.Users).ToList();
        if (ordered.Count == 0 || ordered.Select(participant => participant.UserId).Distinct().Count() != ordered.Count)
        {
            throw new ArgumentException("Participants must be distinct and not empty.", nameof(participants));
        }

        if (ordered.Any(participant => participant.AmountMinor < 0) || ordered.Sum(participant => participant.AmountMinor) != total)
        {
            throw new ArgumentException("Amounts must be non-negative and sum to the total.", nameof(participants));
        }

        return ordered.Select(participant => new ShareAllocation(participant.UserId, participant.AmountMinor, null)).ToList();
    }

    private static void RequireTotal(long total)
    {
        if (total < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(total), "The total must be positive.");
        }
    }

    private static List<Guid> Distinct(IReadOnlyCollection<Guid> users)
    {
        var ordered = users.Distinct().OrderBy(user => user, ExpenseOrdering.Users).ToList();
        if (ordered.Count == 0 || ordered.Count != users.Count)
        {
            throw new ArgumentException("Participants must be distinct and not empty.", nameof(users));
        }

        return ordered;
    }
}

public readonly record struct LedgerEntry(string Currency, Guid UserId, long Delta);

public sealed record ExpenseFact(string Currency, Guid PaidBy, long AmountMinor, IReadOnlyList<(Guid UserId, long AmountMinor)> Shares);

public sealed record SettlementFact(string Currency, Guid From, Guid To, long AmountMinor);

public sealed record TransferSuggestion(Guid From, Guid To, long AmountMinor);

public static class BalanceCalculator
{
    public static Dictionary<string, Dictionary<Guid, long>> Net(IEnumerable<LedgerEntry> entries)
    {
        var result = new Dictionary<string, Dictionary<Guid, long>>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            if (!result.TryGetValue(entry.Currency, out var nets))
            {
                nets = [];
                result[entry.Currency] = nets;
            }

            nets[entry.UserId] = nets.GetValueOrDefault(entry.UserId) + entry.Delta;
        }

        return result;
    }

    public static Dictionary<string, Dictionary<Guid, long>> Net(IEnumerable<ExpenseFact> expenses, IEnumerable<SettlementFact> settlements) =>
        Net(Entries(expenses, settlements));

    public static IEnumerable<LedgerEntry> Entries(IEnumerable<ExpenseFact> expenses, IEnumerable<SettlementFact> settlements)
    {
        foreach (var expense in expenses)
        {
            yield return new LedgerEntry(expense.Currency, expense.PaidBy, expense.AmountMinor);
            foreach (var share in expense.Shares)
            {
                yield return new LedgerEntry(expense.Currency, share.UserId, -share.AmountMinor);
            }
        }

        foreach (var settlement in settlements)
        {
            yield return new LedgerEntry(settlement.Currency, settlement.From, settlement.AmountMinor);
            yield return new LedgerEntry(settlement.Currency, settlement.To, -settlement.AmountMinor);
        }
    }

    public static IReadOnlyList<TransferSuggestion> SettleUp(IReadOnlyDictionary<Guid, long> nets)
    {
        var debts = nets.Where(pair => pair.Value < 0).ToDictionary(pair => pair.Key, pair => -pair.Value);
        var credits = nets.Where(pair => pair.Value > 0).ToDictionary(pair => pair.Key, pair => pair.Value);
        var transfers = new List<TransferSuggestion>();
        while (debts.Count > 0 && credits.Count > 0)
        {
            var debtor = Largest(debts);
            var creditor = Largest(credits);
            var amount = Math.Min(debts[debtor], credits[creditor]);
            transfers.Add(new TransferSuggestion(debtor, creditor, amount));
            Reduce(debts, debtor, amount);
            Reduce(credits, creditor, amount);
        }

        return transfers;
    }

    private static Guid Largest(Dictionary<Guid, long> amounts)
    {
        var best = default(Guid);
        var bestAmount = long.MinValue;
        foreach (var (user, amount) in amounts)
        {
            if (amount > bestAmount || (amount == bestAmount && ExpenseOrdering.CompareUsers(user, best) < 0))
            {
                best = user;
                bestAmount = amount;
            }
        }

        return best;
    }

    private static void Reduce(Dictionary<Guid, long> amounts, Guid user, long amount)
    {
        var remaining = amounts[user] - amount;
        if (remaining == 0)
        {
            amounts.Remove(user);
        }
        else
        {
            amounts[user] = remaining;
        }
    }
}
