using Framily.Api.Modules.Expenses;

namespace Framily.Api.Tests;

public sealed class ExpensesMathTests
{
    private const int Iterations = 4000;

    private static Guid NewGuid(Random random)
    {
        var bytes = new byte[16];
        random.NextBytes(bytes);
        return new Guid(bytes);
    }

    private static List<Guid> Users(Random random, int count) =>
        Enumerable.Range(0, count).Select(_ => NewGuid(random)).ToList();

    private static long RandomTotal(Random random) =>
        random.Next(4) switch
        {
            0 => random.Next(1, 20),
            1 => random.Next(1, 10_000),
            2 => random.NextInt64(1, 1_000_000_001),
            _ => 1_000_000_000 - random.Next(0, 5),
        };

    private static List<int> RandomBasisPoints(Random random, int count)
    {
        var cuts = new SortedSet<int>();
        while (cuts.Count < count - 1)
        {
            cuts.Add(random.Next(1, ExpenseSplitter.FullBasisPoints));
        }

        var points = new List<int>();
        var previous = 0;
        foreach (var cut in cuts)
        {
            points.Add(cut - previous);
            previous = cut;
        }

        points.Add(ExpenseSplitter.FullBasisPoints - previous);
        return points;
    }

    private static long Sum(IEnumerable<ShareAllocation> shares) => shares.Sum(share => share.AmountMinor);

    [Fact]
    public void Equal_split_always_sums_to_the_total_and_differs_by_at_most_one_cent()
    {
        var random = new Random(20260101);
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var users = Users(random, random.Next(1, 40));
            var total = RandomTotal(random);

            var shares = ExpenseSplitter.Equal(total, users);

            Assert.Equal(users.Count, shares.Count);
            Assert.Equal(total, Sum(shares));
            Assert.All(shares, share => Assert.True(share.AmountMinor >= 0));
            Assert.All(shares, share => Assert.Null(share.PercentBasisPoints));
            Assert.True(shares.Max(share => share.AmountMinor) - shares.Min(share => share.AmountMinor) <= 1);
            Assert.Equal(
                users.OrderBy(user => user.ToString(), StringComparer.Ordinal),
                shares.Select(share => share.UserId));
            var baseShare = total / users.Count;
            var remainder = (int)(total - baseShare * users.Count);
            for (var index = 0; index < shares.Count; index++)
            {
                Assert.Equal(baseShare + (index < remainder ? 1 : 0), shares[index].AmountMinor);
            }
        }
    }

    [Fact]
    public void Equal_split_gives_the_extra_cents_to_the_lowest_user_ids_regardless_of_input_order()
    {
        var a = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var b = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var c = Guid.Parse("00000000-0000-0000-0000-000000000003");

        var shares = ExpenseSplitter.Equal(100, [c, a, b]);

        Assert.Equal([a, b, c], shares.Select(share => share.UserId));
        Assert.Equal([34L, 33L, 33L], shares.Select(share => share.AmountMinor));
        Assert.Equal([34L, 33L, 33L], ExpenseSplitter.Equal(100, [b, c, a]).Select(share => share.AmountMinor));
    }

    [Fact]
    public void Equal_split_works_without_decimals_for_yen()
    {
        var users = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

        var shares = ExpenseSplitter.Equal(1000, users);

        Assert.Equal(1000, Sum(shares));
        Assert.Equal([333L, 333L, 334L], shares.Select(share => share.AmountMinor).Order());
        Assert.True(ExpenseCurrencies.TryGetExponent("JPY", out var exponent));
        Assert.Equal(0, exponent);
    }

    [Fact]
    public void Equal_split_of_one_cent_goes_to_a_single_participant()
    {
        var users = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };

        var shares = ExpenseSplitter.Equal(1, users);

        Assert.Equal(1, Sum(shares));
        Assert.Equal(1, shares.Count(share => share.AmountMinor == 1));
        Assert.Equal(2, shares.Count(share => share.AmountMinor == 0));
    }

    [Fact]
    public void Percentage_split_matches_the_largest_remainder_rule()
    {
        var random = new Random(77);
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var users = Users(random, random.Next(1, 20));
            var points = RandomBasisPoints(random, users.Count);
            var total = RandomTotal(random);
            var participants = users.Zip(points, (user, basisPoints) => (user, basisPoints)).ToList();

            var shares = ExpenseSplitter.Percentage(total, participants);

            Assert.Equal(total, Sum(shares));
            Assert.All(shares, share => Assert.True(share.AmountMinor >= 0));
            Assert.Equal(points.Sum(), shares.Sum(share => share.PercentBasisPoints!.Value));

            var expected = Oracle(total, participants);
            foreach (var share in shares)
            {
                Assert.Equal(expected[share.UserId], share.AmountMinor);
                var exact = total * (long)points[users.IndexOf(share.UserId)] / ExpenseSplitter.FullBasisPoints;
                Assert.InRange(share.AmountMinor, exact, exact + 1);
            }
        }
    }

    private static Dictionary<Guid, long> Oracle(long total, List<(Guid User, int BasisPoints)> participants)
    {
        var rows = participants
            .Select(participant => new
            {
                participant.User,
                Floor = total * participant.BasisPoints / 10_000,
                Remainder = total * participant.BasisPoints % 10_000,
            })
            .ToList();
        var leftover = total - rows.Sum(row => row.Floor);
        var winners = rows
            .OrderByDescending(row => row.Remainder)
            .ThenBy(row => row.User.ToString(), StringComparer.Ordinal)
            .Take((int)leftover)
            .Select(row => row.User)
            .ToHashSet();
        return rows.ToDictionary(row => row.User, row => row.Floor + (winners.Contains(row.User) ? 1 : 0));
    }

    [Fact]
    public void Percentage_split_worked_example_with_ties()
    {
        var a = Guid.Parse("00000000-0000-0000-0000-00000000000a");
        var b = Guid.Parse("00000000-0000-0000-0000-00000000000b");
        var c = Guid.Parse("00000000-0000-0000-0000-00000000000c");

        var shares = ExpenseSplitter.Percentage(100, [(c, 3333), (a, 3333), (b, 3334)]);

        Assert.Equal([a, b, c], shares.Select(share => share.UserId));
        Assert.Equal([33L, 34L, 33L], shares.Select(share => share.AmountMinor));
        var tie = ExpenseSplitter.Percentage(10, [(c, 3333), (a, 3333), (b, 3334)]);
        Assert.Equal([3L, 4L, 3L], tie.Select(share => share.AmountMinor));
    }

    [Fact]
    public void Percentage_split_one_cent_split_in_halves_goes_to_the_lowest_user_id()
    {
        var a = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var b = Guid.Parse("00000000-0000-0000-0000-000000000002");

        var shares = ExpenseSplitter.Percentage(1, [(b, 5000), (a, 5000)]);

        Assert.Equal([1L, 0L], shares.Select(share => share.AmountMinor));
    }

    [Fact]
    public void Exact_split_returns_the_given_amounts_and_rejects_wrong_sums()
    {
        var random = new Random(5);
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var users = Users(random, random.Next(1, 15));
            var total = RandomTotal(random);
            var cuts = Enumerable.Range(0, users.Count - 1).Select(_ => random.NextInt64(0, total + 1)).Append(0).Append(total).Order().ToList();
            var amounts = cuts.Zip(cuts.Skip(1), (low, high) => high - low).ToList();
            var participants = users.Zip(amounts, (user, amount) => (user, amount)).ToList();

            var shares = ExpenseSplitter.Exact(total, participants);

            Assert.Equal(total, Sum(shares));
            Assert.All(shares, share => Assert.Equal(amounts[users.IndexOf(share.UserId)], share.AmountMinor));
        }

        var one = Guid.NewGuid();
        Assert.Throws<ArgumentException>(() => ExpenseSplitter.Exact(100, [(one, 99L)]));
        Assert.Throws<ArgumentException>(() => ExpenseSplitter.Exact(100, [(one, 101L)]));
        Assert.Throws<ArgumentException>(() => ExpenseSplitter.Exact(100, [(one, 150L), (Guid.NewGuid(), -50L)]));
    }

    [Fact]
    public void Splitters_reject_invalid_input()
    {
        var one = Guid.NewGuid();
        Assert.Throws<ArgumentOutOfRangeException>(() => ExpenseSplitter.Equal(0, [one]));
        Assert.Throws<ArgumentException>(() => ExpenseSplitter.Equal(10, []));
        Assert.Throws<ArgumentException>(() => ExpenseSplitter.Equal(10, [one, one]));
        Assert.Throws<ArgumentException>(() => ExpenseSplitter.Percentage(10, [(one, 9999)]));
        Assert.Throws<ArgumentException>(() => ExpenseSplitter.Percentage(10, [(one, 10001)]));
        Assert.Throws<ArgumentException>(() => ExpenseSplitter.Percentage(10, [(one, 5000), (Guid.NewGuid(), 0), (Guid.NewGuid(), 5000)]));
    }

    private sealed record World(List<Guid> Members, List<ExpenseFact> Expenses, List<SettlementFact> Settlements);

    private static World RandomWorld(Random random)
    {
        var members = Users(random, random.Next(1, 10));
        var currencies = new[] { "EUR", "USD", "JPY" };
        var expenses = new List<ExpenseFact>();
        for (var index = random.Next(0, 25); index > 0; index--)
        {
            var participants = members.OrderBy(_ => random.Next()).Take(random.Next(1, members.Count + 1)).ToList();
            var total = RandomTotal(random) % 100_000 + 1;
            var shares = random.Next(3) switch
            {
                0 => ExpenseSplitter.Equal(total, participants),
                1 => ExpenseSplitter.Percentage(total, participants.Zip(RandomBasisPoints(random, participants.Count), (user, basisPoints) => (user, basisPoints)).ToList()),
                _ => ExpenseSplitter.Exact(total, participants.Select((user, position) => (user, position == 0 ? total : 0L)).ToList()),
            };
            expenses.Add(new ExpenseFact(currencies[random.Next(currencies.Length)], members[random.Next(members.Count)], total, shares.Select(share => (share.UserId, share.AmountMinor)).ToList()));
        }

        var settlements = new List<SettlementFact>();
        if (members.Count > 1)
        {
            for (var index = random.Next(0, 10); index > 0; index--)
            {
                var from = members[random.Next(members.Count)];
                var to = members.Where(member => member != from).OrderBy(_ => random.Next()).First();
                settlements.Add(new SettlementFact(currencies[random.Next(currencies.Length)], from, to, random.Next(1, 50_000)));
            }
        }

        return new World(members, expenses, settlements);
    }

    [Fact]
    public void Balances_sum_to_zero_per_currency_and_suggestions_settle_everyone()
    {
        var random = new Random(424242);
        for (var iteration = 0; iteration < Iterations; iteration++)
        {
            var world = RandomWorld(random);
            var nets = BalanceCalculator.Net(world.Expenses, world.Settlements);

            foreach (var (currency, perUser) in nets)
            {
                Assert.Equal(0, perUser.Values.Sum());
                var transfers = BalanceCalculator.SettleUp(perUser);

                var after = new Dictionary<Guid, long>(perUser);
                foreach (var transfer in transfers)
                {
                    Assert.NotEqual(transfer.From, transfer.To);
                    Assert.True(transfer.AmountMinor > 0, currency);
                    after[transfer.From] += transfer.AmountMinor;
                    after[transfer.To] -= transfer.AmountMinor;
                }

                Assert.All(after.Values, value => Assert.Equal(0, value));
                Assert.True(transfers.Count <= Math.Max(0, world.Members.Count - 1), $"{transfers.Count} transfers for {world.Members.Count} members");
                Assert.True(transfers.Count <= Math.Max(0, perUser.Count(pair => pair.Value != 0) - 1));
            }
        }
    }

    [Fact]
    public void Suggestions_do_not_depend_on_dictionary_order_and_break_ties_by_user_id()
    {
        var random = new Random(9);
        for (var iteration = 0; iteration < 500; iteration++)
        {
            var users = Users(random, random.Next(2, 9));
            var nets = new Dictionary<Guid, long>();
            long running = 0;
            foreach (var user in users.Skip(1))
            {
                var value = (random.Next(-3, 4)) * 100L;
                nets[user] = value;
                running += value;
            }

            nets[users[0]] = -running;

            var first = BalanceCalculator.SettleUp(nets);
            var shuffled = nets.OrderBy(_ => random.Next()).ToDictionary(pair => pair.Key, pair => pair.Value);
            var second = BalanceCalculator.SettleUp(shuffled);

            Assert.Equal(first, second);
        }

        var a = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var b = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var c = Guid.Parse("00000000-0000-0000-0000-000000000003");
        var d = Guid.Parse("00000000-0000-0000-0000-000000000004");
        var tied = BalanceCalculator.SettleUp(new Dictionary<Guid, long> { [d] = -50, [c] = -50, [b] = 50, [a] = 50 });
        Assert.Equal(
            [new TransferSuggestion(c, a, 50), new TransferSuggestion(d, b, 50)],
            tied);
    }

    [Fact]
    public void Balances_worked_example_matches_the_documented_numbers()
    {
        var alice = Guid.Parse("00000000-0000-0000-0000-00000000000a");
        var bob = Guid.Parse("00000000-0000-0000-0000-00000000000b");
        var carol = Guid.Parse("00000000-0000-0000-0000-00000000000c");
        var dinner = new ExpenseFact("EUR", alice, 10_000, ExpenseSplitter.Equal(10_000, [alice, bob, carol]).Select(share => (share.UserId, share.AmountMinor)).ToList());
        var taxi = new ExpenseFact("EUR", bob, 3_000, [(alice, 1_000L), (bob, 1_000L), (carol, 1_000L)]);
        var repaid = new SettlementFact("EUR", carol, alice, 1_000);

        var nets = BalanceCalculator.Net([dinner, taxi], [repaid])["EUR"];

        Assert.Equal(10_000 - 3_334 - 1_000 - 1_000, nets[alice]);
        Assert.Equal(3_000 - 3_333 - 1_000, nets[bob]);
        Assert.Equal(-3_333 - 1_000 + 1_000, nets[carol]);
        Assert.Equal(0, nets.Values.Sum());
        var transfers = BalanceCalculator.SettleUp(nets);
        Assert.Equal(2, transfers.Count);
        Assert.Equal(new TransferSuggestion(carol, alice, 3_333), transfers[0]);
        Assert.Equal(new TransferSuggestion(bob, alice, 1_333), transfers[1]);
    }

    [Fact]
    public void Currencies_have_the_documented_exponents()
    {
        foreach (var code in new[] { "EUR", "USD", "GBP", "CHF", "SEK", "NOK", "DKK", "PLN", "CZK", "CAD", "AUD" })
        {
            Assert.True(ExpenseCurrencies.TryGetExponent(code, out var exponent));
            Assert.Equal(2, exponent);
        }

        Assert.True(ExpenseCurrencies.TryGetExponent("JPY", out var yen));
        Assert.Equal(0, yen);
        Assert.False(ExpenseCurrencies.TryGetExponent("BTC", out _));
        Assert.False(ExpenseCurrencies.TryGetExponent("eur", out _));
        Assert.False(ExpenseCurrencies.TryGetExponent(null, out _));
        Assert.Equal(12, ExpenseCurrencies.Codes.Count);
    }
}
