using LibFopSLop.Avalonia.Services;

namespace LibFopSLop.Avalonia.Tests;

public sealed class MoneyLogTests
{
    private static readonly DateTimeOffset s_now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private static MoneyLogEntry Entry(int amount, int minutes = 0, string name = "Ann", string reason = "", Guid? id = null) =>
        new(id ?? Guid.NewGuid(), s_now.AddMinutes(minutes), amount, Guid.NewGuid(), false, name, reason, 100);

    [Fact]
    public void ATransactionReportedTwiceCountsOnce()
    {
        var log = new MoneyLog();
        var id = Guid.NewGuid();
        Assert.True(log.Add(Entry(-10, id: id)));
        Assert.False(log.Add(Entry(-10, id: id)));
        Assert.True(log.Add(Entry(5, id: Guid.Empty)));
        Assert.True(log.Add(Entry(5, id: Guid.Empty)));
        Assert.False(log.Add(Entry(0)));
        Assert.Equal((10L, 10L), MoneyLog.Totals(log.Entries));
    }

    [Fact]
    public void SavedPaymentsGoBeforeOnesThatCameWhileLoading()
    {
        var log = new MoneyLog();
        log.Add(Entry(1, minutes: 5));
        log.Add(Entry(2, minutes: 1));
        log.Add(Entry(3, minutes: 2));
        Assert.Equal([1, 3, 2], log.Find(null, null).Select(entry => entry.Amount));
        Assert.Equal([1, 3], log.Find(s_now.AddMinutes(2), " ").Select(entry => entry.Amount));
    }

    [Fact]
    public void FindsByNameOrReason()
    {
        var log = new MoneyLog();
        log.Add(Entry(-10, 1, "Second Life", "to upload"));
        log.Add(Entry(20, 2, "Bob"));
        Assert.Equal(-10, Assert.Single(log.Find(null, "UPLOAD")).Amount);
        Assert.Equal(20, Assert.Single(log.Find(null, "bob")).Amount);
        Assert.Empty(log.Find(null, "carol"));
    }

    [Fact]
    public void KeepsTheNewestOfTooMany()
    {
        var log = new MoneyLog();
        for (var index = 1; index <= MoneyLog.Largest + 3; index++)
        {
            log.Add(Entry(index, minutes: index));
        }

        Assert.Equal(MoneyLog.Largest, log.Entries.Count);
        Assert.Equal(4, log.Entries[0].Amount);
    }

    [Fact]
    public void ALineReadsBackAndADamagedOneIsLeftOut()
    {
        var entry = Entry(-7, name: "Zoë \"Z\"", reason: "for a\nlamp");
        var line = MoneyLog.ToLine(entry);
        Assert.DoesNotContain('\n', line);
        Assert.Equal(entry, MoneyLog.ParseLine(line));
        Assert.Null(MoneyLog.ParseLine(line[..20]));
        Assert.Null(MoneyLog.ParseLine(string.Empty));
        Assert.Equal(string.Empty, MoneyLog.ParseLine("{\"Amount\":3}")!.PartyName);
    }

    [Fact]
    public void AFeeWithoutAPaymentIsFoundAfterAPause()
    {
        var reconciler = new BalanceReconciler();
        reconciler.BalanceChanged(-10, s_now);
        Assert.Equal(0, reconciler.Take(s_now.AddSeconds(4)));
        Assert.Equal(-10, reconciler.Take(s_now.AddSeconds(5)));
        Assert.Equal(0, reconciler.Take(s_now.AddSeconds(20)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APaymentThatChangesNoBalanceIsNotTurnedIntoAFee(bool afterAnotherPayment)
    {
        var reconciler = new BalanceReconciler();
        if (afterAnotherPayment)
        {
            reconciler.PaymentReported(Guid.NewGuid(), -5, s_now.AddMinutes(-1));
            reconciler.BalanceChanged(-5, s_now.AddMinutes(-1));
        }

        reconciler.PaymentReported(Guid.NewGuid(), 1, s_now);

        Assert.Equal(0, reconciler.Take(s_now.AddSeconds(5)));
        Assert.Equal(0, reconciler.Unexplained);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void APaymentExplainsItsChangeInEitherOrderAndOnce(bool balanceFirst)
    {
        var reconciler = new BalanceReconciler();
        var id = Guid.NewGuid();
        if (balanceFirst)
        {
            reconciler.BalanceChanged(-25, s_now);
        }

        reconciler.PaymentReported(id, -25, s_now);
        reconciler.PaymentReported(id, -25, s_now);
        if (balanceFirst == false)
        {
            reconciler.BalanceChanged(-25, s_now);
        }

        Assert.Equal(0, reconciler.Unexplained);
        reconciler.BalanceChanged(-35, s_now.AddSeconds(1));
        reconciler.PaymentReported(Guid.NewGuid(), -25, s_now.AddSeconds(1));
        Assert.Equal(-10, reconciler.Take(s_now.AddSeconds(9)));
    }

    [Fact]
    public void CsvQuotesNamesAndDefusesFormulas()
    {
        var lines = MoneyLog.ToCsv([Entry(-7, name: "=1+1", reason: "a \"b\", c")]).Split("\r\n");
        Assert.Equal("Time,Amount,Name,For,Balance", lines[0]);
        Assert.EndsWith(",-7,\"'=1+1\",\"a \"\"b\"\", c\",100", lines[1]);
    }
}
