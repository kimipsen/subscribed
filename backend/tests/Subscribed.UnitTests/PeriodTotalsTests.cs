using System.Globalization;
using Subscribed.Subscriptions.Domain;
using Xunit;

namespace Subscribed.UnitTests;

public sealed class ReportPeriodTests
{
    private static readonly DateOnly Today = new(2026, 11, 13);

    private static ReportPeriod Parse(string wire, DateOnly today)
    {
        Assert.True(ReportPeriod.TryParse(wire, today, out var period), wire);
        return period;
    }

    [Theory]
    [InlineData("year-2026", 2026)]
    [InlineData("year-1900", 1900)]
    [InlineData("year-9999", 9999)]
    public void A_calendar_year_spans_january_first_to_december_thirty_first(string wire, int year)
    {
        var period = Parse(wire, Today);
        Assert.Equal(ReportPeriodKind.CalendarYear, period.Kind);
        Assert.Equal(year, period.Year);
        Assert.Equal(new DateOnly(year, 1, 1), period.From);
        Assert.Equal(new DateOnly(year, 12, 31), period.To);
        Assert.Equal(wire, period.ToWire());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("year-0")]
    [InlineData("year-0000")]
    [InlineData("year-1899")]
    [InlineData("year-899")]
    [InlineData("year-10000")]
    [InlineData("year-99999")]
    [InlineData("year-2026 ")]
    [InlineData(" year-2026")]
    [InlineData("Year-2026")]
    [InlineData("year-+026")]
    [InlineData("year--026")]
    [InlineData("year-20x6")]
    [InlineData("year-２０２６")]
    [InlineData("Last-12-months")]
    [InlineData("last-12-months ")]
    [InlineData("next-12-month")]
    public void Anything_else_does_not_parse(string? wire)
    {
        Assert.False(ReportPeriod.TryParse(wire, Today, out var fallback));
        Assert.Equal(ReportPeriod.CurrentYear(Today), fallback);
    }

    [Theory]
    // today, last from, next to
    [InlineData("2024-02-29", "2023-03-01", "2025-02-27")]
    [InlineData("2026-01-31", "2025-02-01", "2027-01-30")]
    [InlineData("2026-03-31", "2025-04-01", "2027-03-30")]
    [InlineData("2026-12-31", "2026-01-01", "2027-12-30")]
    [InlineData("2026-11-13", "2025-11-14", "2027-11-12")]
    public void The_rolling_windows_are_pinned(string today, string lastFrom, string nextTo)
    {
        var day = DateOnly.Parse(today, CultureInfo.InvariantCulture);
        var last = Parse("last-12-months", day);
        Assert.Equal(ReportPeriodKind.Last12Months, last.Kind);
        Assert.Null(last.Year);
        Assert.Equal(DateOnly.Parse(lastFrom, CultureInfo.InvariantCulture), last.From);
        Assert.Equal(day, last.To);
        Assert.Equal("last-12-months", last.ToWire());

        var next = Parse("next-12-months", day);
        Assert.Equal(ReportPeriodKind.Next12Months, next.Kind);
        Assert.Equal(day, next.From);
        Assert.Equal(DateOnly.Parse(nextTo, CultureInfo.InvariantCulture), next.To);
        Assert.Equal("next-12-months", next.ToWire());
    }

    [Fact]
    public void On_the_leap_day_one_window_is_366_days_and_the_other_365()
    {
        var day = new DateOnly(2024, 2, 29);
        var last = Parse("last-12-months", day);
        var next = Parse("next-12-months", day);
        Assert.Equal(366, last.To.DayNumber - last.From.DayNumber + 1);
        Assert.Equal(365, next.To.DayNumber - next.From.DayNumber + 1);
    }

    [Fact]
    public void The_default_period_is_the_current_calendar_year()
    {
        var period = ReportPeriod.CurrentYear(Today);
        Assert.Equal("year-2026", period.ToWire());
    }

    [Fact]
    public void Years_with_no_subscription_are_the_current_and_next_year()
    {
        Assert.Equal([2026, 2027], ReportPeriod.Years([], Today));
    }

    [Fact]
    public void Years_start_at_the_earliest_start_of_a_non_removed_subscription()
    {
        var early = Sub("2023-05-01");
        var late = Sub("2026-02-01");
        var removed = Sub("2019-01-01");
        removed.Removed = true;
        var future = Sub("2031-01-01");

        Assert.Equal([2023, 2024, 2025, 2026, 2027], ReportPeriod.Years([late, early, removed], Today));
        Assert.Equal([2026, 2027], ReportPeriod.Years([future], Today));
    }

    private static SubscriptionState Sub(string start) =>
        SubscriptionState.Rehydrate(SubscriptionDecisionTests.Added(SubscriptionDecisionTests.Input(start: start)));
}

/// <summary>Builders and the independent charge-enumerating oracle shared by the charge and period-cost tests.</summary>
internal static class ChargeTestKit
{
    /// <summary>A price change: the date, the plain amount, and the cadence it switches to (null keeps the base cadence).</summary>
    public readonly record struct Chg(DateOnly From, decimal Amount, Cadence? Cadence = null);

    public static DateOnly D(string text) => DateOnly.Parse(text, CultureInfo.InvariantCulture);

    public static string Iso(DateOnly day) => day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static SubscriptionState Build(
        DateOnly start,
        DateOnly? end,
        decimal amount,
        string unit = Cadence.Month,
        int count = 1,
        params (DateOnly From, decimal Amount)[] changes) =>
        BuildWithEntries(start, end, amount, new Cadence(unit, count), [.. changes.Select(c => new Chg(c.From, c.Amount))]);

    /// <summary>Builds a state with a base cadence and price entries that may each carry their own cadence. It bypasses every validation.</summary>
    public static SubscriptionState BuildWithEntries(DateOnly start, DateOnly? end, decimal amount, Cadence cadence, params Chg[] changes)
    {
        var state = new SubscriptionState
        {
            Id = "subscription-x",
            Currency = "DKK",
            StartDate = start,
            EndDate = end,
            InitialEntryId = "e0",
            Entries = [new PriceEntryState { EntryId = "e0", EffectiveFrom = start, Amount = amount, CadenceUnit = cadence.Unit, CadenceCount = cadence.Count }],
        };
        var n = 1;
        foreach (var change in changes)
        {
            var next = change.Cadence ?? cadence;
            state.Entries.Add(new PriceEntryState { EntryId = "e" + n++, EffectiveFrom = change.From, Amount = change.Amount, CadenceUnit = next.Unit, CadenceCount = next.Count });
        }

        return state;
    }

    public static PausePeriod Pause(string from, string? to, string id = "p") => new(id, D(from), to is null ? null : D(to));

    public static ReportPeriod Window(string from, string to) => new(ReportPeriodKind.CalendarYear, null, D(from), D(to));

    public sealed record OracleResult(Fraction Cost, int Days, List<DateOnly> Dates, List<decimal> Amounts);

    /// <summary>
    /// Enumerates the charges without ever calling <c>ChargeSchedule</c>, <c>PriceInEffect</c> or <c>IsPausedOn</c>. It walks every day
    /// from the subscription start date (not the period start) through the period end and keeps its own state machine: the anchor and
    /// the cadence of the current schedule. On each day it applies, in order, the end-date test, the pause test, a restart (the start
    /// date, a resume date after the start, or an entry whose cadence differs from the entry before it) and then a charge test with its
    /// own calendar arithmetic. A charge is recorded only when its date is inside the period. It also counts its own chargeable days
    /// inside the period.
    /// </summary>
    public static OracleResult Oracle(SubscriptionState state, ReportPeriod period, IReadOnlyList<PausePeriod> pauses)
    {
        var entries = state.Entries.OrderBy(e => e.EffectiveFrom).ToList();
        var cost = Fraction.Zero;
        var days = 0;
        var dates = new List<DateOnly>();
        var amounts = new List<decimal>();
        DateOnly? anchor = null;
        var cadence = default(Cadence);
        var lastDay = state.EndDate is { } end && end < period.To ? end : period.To;
        for (var number = state.StartDate.DayNumber; number <= lastDay.DayNumber; number++)
        {
            var day = DateOnly.FromDayNumber(number);
            var paused = false;
            foreach (var p in pauses)
            {
                if (day >= p.PauseDate && (p.ResumeDate is null || day < p.ResumeDate.Value))
                {
                    paused = true;
                }
            }

            if (paused)
            {
                continue;
            }

            var price = entries[0];
            foreach (var entry in entries)
            {
                if (entry.EffectiveFrom <= day)
                {
                    price = entry;
                }
            }

            var restart = day == state.StartDate || pauses.Any(p => p.ResumeDate == day && day > state.StartDate);
            for (var i = 1; i < entries.Count; i++)
            {
                if (entries[i].EffectiveFrom == day && day > state.StartDate && entries[i].Cadence != entries[i - 1].Cadence)
                {
                    restart = true;
                }
            }

            if (restart)
            {
                anchor = day;
                cadence = price.Cadence;
            }

            if (day >= period.From)
            {
                days++;
                if (anchor is { } a && IsChargeDay(a, cadence, day))
                {
                    cost += Fraction.FromDecimal(price.Amount);
                    dates.Add(day);
                    amounts.Add(price.Amount);
                }
            }
        }

        return new OracleResult(cost, days, dates, amounts);
    }

    private static bool IsChargeDay(DateOnly anchor, Cadence cadence, DateOnly day)
    {
        if (day < anchor)
        {
            return false;
        }

        switch (cadence.Unit)
        {
            case Cadence.Week:
                return (day.DayNumber - anchor.DayNumber) % (7 * cadence.Count) == 0;
            case Cadence.Month:
                {
                    var months = ((day.Year - anchor.Year) * 12) + day.Month - anchor.Month;
                    return months % cadence.Count == 0 && day.Day == Math.Min(anchor.Day, DateTime.DaysInMonth(day.Year, day.Month));
                }

            default:
                {
                    var years = day.Year - anchor.Year;
                    return years % cadence.Count == 0 && day.Month == anchor.Month && day.Day == Math.Min(anchor.Day, DateTime.DaysInMonth(day.Year, day.Month));
                }
        }
    }
}

public sealed class PeriodCostTests
{
    private static readonly DateOnly Today = SubscriptionDecisionTests.Today;
    private static readonly ReportPeriod Year2026 = ReportPeriod.ForYear(2026);

    private static Cadence[] Cadences { get; } =
    [
        new(Cadence.Week, 1), new(Cadence.Week, 2), new(Cadence.Month, 1), new(Cadence.Month, 2), new(Cadence.Month, 3),
        new(Cadence.Year, 1), new(Cadence.Year, 2), new(Cadence.Year, 3),
    ];

    private static DateOnly D(string text) => ChargeTestKit.D(text);

    private static SubscriptionState Build(DateOnly start, DateOnly? end, decimal amount, string unit = Cadence.Month, int count = 1, params (DateOnly From, decimal Amount)[] changes) =>
        ChargeTestKit.Build(start, end, amount, unit, count, changes);

    private static PausePeriod Pause(string from, string? to, string id = "p") => ChargeTestKit.Pause(from, to, id);

    private static PeriodCharge Cost(SubscriptionState state, ReportPeriod period, params PausePeriod[] pauses) =>
        SubscriptionCalculator.PeriodCost(state, period, pauses);

    private static ReportPeriod Window(string from, string to) => ChargeTestKit.Window(from, to);

    private static Fraction Whole(decimal amount) => Fraction.FromDecimal(amount);

    private static string[] Dates(SubscriptionState state, ReportPeriod period, params PausePeriod[] pauses) =>
        [.. ChargeSchedule.Charges(state, period, pauses).Select(c => ChargeTestKit.Iso(c.Date))];

    // ---- worked examples -------------------------------------------------------------------------

    [Fact]
    public void Acceptance_1_a_price_change_in_the_year_gives_1320_00()
    {
        var state = Build(D("2026-01-01"), null, 100m, Cadence.Month, 1, (D("2026-07-01"), 120m));
        var charge = Cost(state, Year2026);

        // Six charges of 100 and six of 120: nothing is prorated.
        Assert.Equal(Whole(1320m), charge.Cost);
        Assert.Equal(365, charge.ChargedDays);
        Assert.Equal(12, ChargeSchedule.Charges(state, Year2026, []).Count);
        Assert.Equal(1320.00m, Money.RoundHalfAwayFromZero(charge.Cost, 2));
        Assert.Equal(1320.00m, Assert.Single(SubscriptionCalculator.Totals([state], Year2026, TestZones.Utc, Today)).Total);
    }

    [Fact]
    public void Acceptance_3_a_start_on_october_first_counts_the_three_charges_from_october_to_december()
    {
        var charge = Cost(Build(D("2026-10-01"), null, 100m), Year2026);
        Assert.Equal(92, charge.ChargedDays);
        Assert.Equal(Whole(300m), charge.Cost);
    }

    [Fact]
    public void Acceptance_3_an_end_on_march_thirty_first_counts_the_charges_up_to_it()
    {
        var state = Build(D("2024-01-01"), D("2026-03-31"), 100m);
        var charge = Cost(state, Year2026);
        Assert.Equal(90, charge.ChargedDays);
        Assert.Equal(Whole(300m), charge.Cost);
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01"], Dates(state, Year2026));
    }

    [Fact]
    public void A_pause_inside_the_period_skips_its_charge_and_the_resume_date_restarts_the_schedule()
    {
        var state = Build(D("2024-01-01"), null, 100m);
        var pause = Pause("2026-03-01", "2026-04-01");
        var charge = Cost(state, Year2026, pause);

        // No charge on Mar 1 (paused); Apr 1 is the resume date, charged, and the new anchor: 2 + 9 charges.
        Assert.Equal(Whole(1100m), charge.Cost);
        Assert.Equal(365 - 31, charge.ChargedDays);
        Assert.Equal(11, ChargeSchedule.Charges(state, Year2026, [pause]).Count);

        // The resume date itself is chargeable again.
        var oneDay = Window("2026-04-01", "2026-04-01");
        Assert.Equal(1, Cost(state, oneDay, pause).ChargedDays);
        Assert.Equal(Whole(100m), Cost(state, oneDay, pause).Cost);
        Assert.Equal(0, Cost(state, Window("2026-03-31", "2026-03-31"), pause).ChargedDays);
        Assert.Equal(0, Cost(state, Window("2026-03-01", "2026-03-01"), pause).ChargedDays);
        Assert.Equal(Fraction.Zero, Cost(state, Window("2026-03-01", "2026-03-01"), pause).Cost);
    }

    [Fact]
    public void A_pause_that_spans_a_price_change_is_not_charged_at_either_price()
    {
        var state = Build(D("2024-01-01"), null, 100m, Cadence.Month, 1, (D("2026-06-01"), 200m));
        var charge = Cost(state, Year2026, Pause("2026-05-01", "2026-07-01"));

        // Jan 1 - Apr 1 at 100 (4 charges), then the restart on Jul 1 and Aug 1 - Dec 1 at 200 (6 charges).
        Assert.Equal(Whole((4 * 100m) + (6 * 200m)), charge.Cost);
        Assert.Equal(120 + 184, charge.ChargedDays);
    }

    [Fact]
    public void Acceptance_9_an_open_pause_has_no_charge_from_its_date_in_the_next_twelve_months()
    {
        var state = Build(D("2024-01-01"), null, 100m);
        Assert.True(ReportPeriod.TryParse("next-12-months", Today, out var next));
        var charge = Cost(state, next, Pause("2026-11-13", null));
        Assert.Equal(Fraction.Zero, charge.Cost);
        Assert.Equal(0, charge.ChargedDays);
        Assert.Empty(Dates(state, next, Pause("2026-11-13", null)));

        // The same open pause costs nothing from today on, but the days before it still count in a calendar year.
        var year = Cost(state, Year2026, Pause("2026-11-13", null));
        Assert.Equal(316, year.ChargedDays);
        Assert.Equal(Whole(1100m), year.Cost);

        // A pause starting mid-window keeps only the charges before it.
        var midWindow = Pause("2027-03-10", null);
        Assert.Equal(["2026-12-01", "2027-01-01", "2027-02-01", "2027-03-01"], Dates(state, next, midWindow));
        Assert.Equal(Whole(400m), Cost(state, next, midWindow).Cost);
    }

    [Fact]
    public void A_pause_outside_the_start_and_end_dates_changes_nothing()
    {
        var state = Build(D("2026-03-01"), D("2026-09-30"), 100m);
        var plain = Cost(state, Year2026);
        var paused = Cost(state, Year2026, Pause("2025-12-01", "2026-03-01"), Pause("2026-10-01", null));
        Assert.Equal(plain, paused);
        Assert.Equal(214, plain.ChargedDays);
        Assert.Equal(Whole(700m), plain.Cost);
        Assert.Equal(7, ChargeSchedule.Charges(state, Year2026, []).Count);
    }

    [Fact]
    public void A_scheduled_price_change_after_today_applies_only_in_the_next_twelve_months()
    {
        var state = Build(D("2024-01-01"), null, 100m, Cadence.Month, 1, (D("2027-01-01"), 150m));
        Assert.True(ReportPeriod.TryParse("last-12-months", Today, out var last));
        Assert.True(ReportPeriod.TryParse("next-12-months", Today, out var next));

        // Dec 1 2025 ... Nov 1 2026: twelve charges of 100.
        Assert.Equal(Whole(1200m), Cost(state, last).Cost);

        // Dec 1 2026 at 100, then Jan 1 ... Nov 1 2027 at 150: 100 + 11 * 150.
        Assert.Equal(Whole(100m + (11 * 150m)), Cost(state, next).Cost);
    }

    [Fact]
    public void A_same_cadence_price_entry_on_the_end_date_adds_no_charge()
    {
        // Jun 30 is not a charge date, and a same-cadence price change does not restart the schedule: Jan 1 - Jun 1 at 100.
        // (Per day, the last day used to be charged at the new price; with charges that day is simply not a charge date.)
        var state = Build(D("2026-01-01"), D("2026-06-30"), 100m, Cadence.Month, 1, (D("2026-06-30"), 200m));
        var charge = Cost(state, Year2026);
        Assert.Equal(Whole(600m), charge.Cost);
        Assert.Equal(181, charge.ChargedDays);
    }

    [Fact]
    public void Single_day_and_zero_day_ranges()
    {
        var state = Build(D("2026-06-15"), D("2026-06-15"), 100m);
        Assert.Equal(Whole(100m), Cost(state, Year2026).Cost);
        Assert.Equal(1, Cost(state, Year2026).ChargedDays);

        var before = Build(D("2026-06-16"), null, 100m);
        Assert.Equal(new PeriodCharge(Fraction.Zero, 0), Cost(before, Window("2026-06-01", "2026-06-15")));
        var after = Build(D("2024-01-01"), D("2026-05-31"), 100m);
        Assert.Equal(new PeriodCharge(Fraction.Zero, 0), Cost(after, Window("2026-06-01", "2026-06-15")));
    }

    [Fact]
    public void A_leap_year_has_the_same_charge_count_and_a_charge_belongs_to_exactly_one_adjacent_window()
    {
        var state = Build(D("2020-01-01"), null, 100m);
        var leap = Cost(state, ReportPeriod.ForYear(2024));
        Assert.Equal(Whole(1200m), leap.Cost);
        Assert.Equal(366, leap.ChargedDays);

        // The Jan 1 charge is in the second window only.
        var crossing = Cost(state, Window("2023-12-31", "2024-01-01"));
        Assert.Equal(Whole(100m), crossing.Cost);
        Assert.Equal(2, crossing.ChargedDays);

        // A month-end anchor: Dec 31 is counted in the first window, Jan 31 in the second, never in both.
        var monthEnd = Build(D("2020-12-31"), null, 100m);
        Assert.Equal(Whole(100m), Cost(monthEnd, Window("2023-12-31", "2023-12-31")).Cost);
        Assert.Equal(Fraction.Zero, Cost(monthEnd, Window("2024-01-01", "2024-01-30")).Cost);
        Assert.Equal(Whole(100m), Cost(monthEnd, Window("2024-01-31", "2024-01-31")).Cost);
    }

    [Fact]
    public void The_extreme_years_do_not_overflow()
    {
        Assert.True(ReportPeriod.TryParse("year-1900", Today, out var first));
        var old = Build(D("1900-01-01"), null, 100m);
        Assert.Equal(Whole(1200m), Cost(old, first).Cost);
        Assert.Equal(new PeriodCharge(Fraction.Zero, 4), Cost(old, Window("1900-12-28", "1900-12-31")));

        Assert.True(ReportPeriod.TryParse("year-9999", Today, out var last));
        var late = Build(D("9999-12-01"), null, 100m);
        var charge = Cost(late, last, Pause("9999-12-10", "9999-12-20"));
        Assert.Equal(31 - 10, charge.ChargedDays);
        Assert.Equal(Whole(200m), charge.Cost);   // Dec 1 and the restart on Dec 20
        Assert.Equal(new PeriodCharge(Whole(100m), 1), Cost(Build(D("9999-12-31"), null, 100m), Window("9999-12-30", "9999-12-31")));
        Assert.Equal(new PeriodCharge(Fraction.Zero, 0), Cost(Build(D("9999-12-31"), null, 100m), Window("9999-12-30", "9999-12-30")));

        Assert.Equal(Whole(100m), Cost(Build(D("9999-03-01"), null, 100m, Cadence.Year), last).Cost);
        Assert.Equal(Whole(100m), Cost(Build(D("9999-12-31"), null, 100m), last).Cost);
    }

    // ---- invariants ------------------------------------------------------------------------------

    [Fact]
    public void A_full_calendar_year_is_a_whole_number_of_charges_for_monthly_and_yearly_cadences()
    {
        foreach (var year in new[] { 2024, 2026 })
        {
            var period = ReportPeriod.ForYear(year);
            Assert.Equal(Whole(12 * 12.34m), Cost(Build(D("2020-01-01"), null, 12.34m, Cadence.Month, 1), period).Cost);
            Assert.Equal(Whole(4 * 12.34m), Cost(Build(D("2020-01-01"), null, 12.34m, Cadence.Month, 3), period).Cost);
            Assert.Equal(Whole(12.34m), Cost(Build(D("2020-01-01"), null, 12.34m, Cadence.Year, 1), period).Cost);
            Assert.Equal(12, ChargeSchedule.Charges(Build(D("2020-01-01"), null, 12.34m), period, []).Count);
            Assert.Single(ChargeSchedule.Charges(Build(D("2020-01-01"), null, 12.34m, Cadence.Year, 1), period, []));
        }
    }

    [Fact]
    public void Splitting_a_range_in_two_never_changes_the_total_or_the_charges()
    {
        var plain = Build(D("2020-01-01"), null, 7.77m, Cadence.Month, 1);
        var busy = Build(D("2020-01-31"), null, 7.77m, Cadence.Month, 1, (D("2024-03-15"), 9.5m));
        var states = new List<(SubscriptionState State, PausePeriod[] Pauses)> { (plain, []), (busy, [Pause("2024-05-01", "2024-07-20")]) };
        foreach (var cadence in Cadences)
        {
            states.Add((Build(D("2020-01-01"), null, 7.77m, cadence.Unit, cadence.Count), []));
        }

        var splits = new[] { "2023-06-16", "2023-12-31", "2024-01-01", "2024-02-29", "2024-12-31", "2025-01-01", "2025-03-09" };
        foreach (var (state, pauses) in states)
        {
            var whole = Window("2023-06-15", "2025-03-09");
            var wholeCharges = ChargeSchedule.Charges(state, whole, pauses);
            var wholeCost = Cost(state, whole, pauses);
            foreach (var split in splits)
            {
                var cut = D(split);
                var leftPeriod = new ReportPeriod(ReportPeriodKind.CalendarYear, null, D("2023-06-15"), cut.AddDays(-1));
                var rightPeriod = new ReportPeriod(ReportPeriodKind.CalendarYear, null, cut, D("2025-03-09"));
                var left = Cost(state, leftPeriod, pauses);
                var right = Cost(state, rightPeriod, pauses);
                Assert.Equal(wholeCost.Cost, left.Cost + right.Cost);
                Assert.Equal(wholeCost.ChargedDays, left.ChargedDays + right.ChargedDays);
                Assert.Equal(wholeCharges, [.. ChargeSchedule.Charges(state, leftPeriod, pauses), .. ChargeSchedule.Charges(state, rightPeriod, pauses)]);
            }
        }
    }

    [Fact]
    public void Shifting_only_the_window_never_changes_a_charge_date_or_amount()
    {
        var state = ChargeTestKit.BuildWithEntries(
            D("2022-01-31"),
            null,
            10m,
            new Cadence(Cadence.Month, 1),
            new ChargeTestKit.Chg(D("2023-04-10"), 20m),
            new ChargeTestKit.Chg(D("2024-02-12"), 300m, new Cadence(Cadence.Year, 1)));
        PausePeriod[] pauses = [Pause("2023-08-01", "2023-09-09")];
        var all = ChargeSchedule.Charges(state, Window("2022-01-01", "2026-12-31"), pauses);
        foreach (var (from, to) in new[] { ("2022-06-01", "2023-05-31"), ("2023-08-15", "2024-03-01"), ("2024-02-12", "2026-12-31"), ("2025-01-01", "2025-01-01") })
        {
            var window = Window(from, to);
            Assert.Equal(all.Where(c => c.Date >= window.From && c.Date <= window.To), ChargeSchedule.Charges(state, window, pauses));
        }
    }

    // ---- independent charge-enumerating oracle ---------------------------------------------------

    private sealed record Scenario(string Name, DateOnly Start, DateOnly? End, ChargeTestKit.Chg[] Changes, PausePeriod[] Pauses, Cadence? Base = null);

    private static ChargeTestKit.Chg Ch(DateOnly from, decimal amount, Cadence? cadence = null) => new(from, amount, cadence);

    /// <summary>Scenarios that run once per cadence of the matrix.</summary>
    private static IEnumerable<Scenario> Scenarios(ReportPeriod p)
    {
        var f = p.From;
        var t = p.To;
        var jan1 = Enumerable.Range(f.Year + 1, 2).Select(y => new DateOnly(y, 1, 1)).FirstOrDefault(d => d > f && d <= t);
        if (jan1 == default)
        {
            jan1 = f.AddDays(5);
        }

        var early = f.AddDays(-400);
        PausePeriod P(DateOnly from, DateOnly? to, string id = "p") => new(id, from, to);

        yield return new("constant", early, null, [], []);
        yield return new("change-on-from", early, null, [Ch(f, 20.25m)], []);
        yield return new("change-on-to", early, null, [Ch(t, 20.25m)], []);
        yield return new("change-on-jan1", early, null, [Ch(jan1, 20.25m)], []);
        yield return new("change-day-before-jan1", early, null, [Ch(jan1.AddDays(-1), 20.25m)], []);
        yield return new("pause-resume-exclusive", early, null, [], [P(f.AddDays(30), f.AddDays(60))]);
        yield return new("change-at-pause-start", early, null, [Ch(f.AddDays(30), 14.5m)], [P(f.AddDays(30), f.AddDays(60))]);
        yield return new("change-at-resume", early, null, [Ch(f.AddDays(60), 14.5m)], [P(f.AddDays(30), f.AddDays(60))]);
        yield return new("pause-spans-change", early, null, [Ch(f.AddDays(50), 14.5m)], [P(f.AddDays(20), f.AddDays(80))]);
        yield return new("open-pause", early, null, [], [P(f.AddDays(100), null)]);
        yield return new("pause-starts-before-period", early, null, [], [P(f.AddDays(-10), f.AddDays(5))]);
        yield return new("pause-covers-period", early, null, [], [P(f.AddDays(-1), t.AddDays(1))]);
        yield return new("adjacent-pauses", early, null, [], [P(f.AddDays(10), f.AddDays(20), "a"), P(f.AddDays(20), f.AddDays(30), "b")]);
        yield return new("overlapping-pauses", early, null, [], [P(f.AddDays(10), f.AddDays(20), "a"), P(f.AddDays(15), f.AddDays(25), "b")]);
        yield return new("start-inside", f.AddDays(10), null, [], []);
        yield return new("end-inside", early, t.AddDays(-10), [], []);
        yield return new("start-on-last-day", t, null, [], []);
        yield return new("end-on-first-day", early, f, [], []);
        yield return new("ended-before", early, f.AddDays(-1), [], []);
        yield return new("starts-after", t.AddDays(1), null, [], []);
        yield return new("change-on-end-date", early, t.AddDays(-5), [Ch(t.AddDays(-5), 14.5m)], []);
        yield return new("pauses-outside-dates", f.AddDays(10), t.AddDays(-10), [], [P(f.AddDays(-30), f.AddDays(10), "a"), P(t.AddDays(-10), t.AddDays(20), "b")]);
        yield return new("many-changes", early, null, [Ch(f.AddDays(7), 14.5m), Ch(f.AddDays(40), 20.25m), Ch(f.AddDays(200), 7.3m), Ch(jan1, 9.1m)], [P(f.AddDays(41), f.AddDays(45))]);
        yield return new("start-inside-pause", f.AddDays(10), null, [], [P(f.AddDays(5), f.AddDays(40))]);
        yield return new("resume-on-start", f.AddDays(10), null, [], [P(f.AddDays(-30), f.AddDays(10))]);
        yield return new("pause-after-end", early, f.AddDays(50), [], [P(f.AddDays(60), f.AddDays(90))]);
        yield return new("start-on-first-of-period", f, null, [], []);
    }

    /// <summary>Scenarios with their own cadences: restarts, month-end anchors and history before the period. They run once per period.</summary>
    private static IEnumerable<Scenario> FixedScenarios(ReportPeriod p)
    {
        var f = p.From;
        var early = f.AddDays(-400);
        var month = new Cadence(Cadence.Month, 1);
        var year = new Cadence(Cadence.Year, 1);
        var week = new Cadence(Cadence.Week, 1);
        var quarter = new Cadence(Cadence.Month, 3);
        var firstOfPeriodMonth = new DateOnly(f.Year, f.Month, 1);
        PausePeriod P(DateOnly from, DateOnly? to, string id = "p") => new(id, from, to);

        yield return new("cadence-change-in-pause", early, null, [Ch(f.AddDays(50), 30m, year)], [P(f.AddDays(20), f.AddDays(80))]) { Base = month };
        yield return new("cadence-change-on-resume", early, null, [Ch(f.AddDays(60), 30m, year)], [P(f.AddDays(30), f.AddDays(60))]) { Base = month };
        yield return new("cadence-change-on-pause-date", early, null, [Ch(f.AddDays(30), 30m, year)], [P(f.AddDays(30), f.AddDays(90))]) { Base = month };
        yield return new("resume-on-old-charge-date", new DateOnly(f.Year - 2, f.Month, 1), null, [], [P(firstOfPeriodMonth.AddMonths(1).AddDays(3), firstOfPeriodMonth.AddMonths(3))]) { Base = month };
        yield return new("pause-starts-on-charge-date", new DateOnly(f.Year - 2, f.Month, 1), null, [], [P(firstOfPeriodMonth.AddMonths(2), firstOfPeriodMonth.AddMonths(2).AddDays(40))]) { Base = month };
        yield return new("same-cadence-entry-on-charge-date", new DateOnly(f.Year - 2, f.Month, 1), null, [Ch(firstOfPeriodMonth.AddMonths(2), 20.25m)], []) { Base = month };
        yield return new("month-end-29", new DateOnly(f.Year - 3, 1, 29), null, [], []) { Base = month };
        yield return new("month-end-30", new DateOnly(f.Year - 3, 1, 30), null, [], []) { Base = month };
        yield return new("month-end-31", new DateOnly(f.Year - 3, 1, 31), null, [], []) { Base = month };
        yield return new("month-end-31-quarterly", new DateOnly(f.Year - 3, 1, 31), null, [], []) { Base = quarter };
        yield return new("month-end-31-with-pause", new DateOnly(f.Year - 3, 1, 31), null, [], [P(f.AddDays(20), f.AddDays(70))]) { Base = month };
        yield return new("leap-day-yearly", new DateOnly(2020, 2, 29), null, [], []) { Base = year };
        yield return new("same-unit-other-count", early, null, [Ch(f.AddDays(45), 12m, quarter)], []) { Base = month };
        yield return new("month-to-year", early, null, [Ch(f.AddDays(100), 30m, year)], []) { Base = month };
        yield return new("year-to-month", early, null, [Ch(f.AddDays(100), 3m, month)], []) { Base = year };
        yield return new("week-to-month", early, null, [Ch(f.AddDays(100), 3m, month)], []) { Base = week };
        yield return new("month-to-week", early, null, [Ch(f.AddDays(100), 3m, week)], []) { Base = month };
        yield return new("cadence-A-B-A", early, null, [Ch(f.AddDays(30), 30m, year), Ch(f.AddDays(150), 11m)], []) { Base = month };
        yield return new("cadence-A-B-A-with-pause", early, null, [Ch(f.AddDays(30), 30m, year), Ch(f.AddDays(150), 11m)], [P(f.AddDays(140), f.AddDays(170))]) { Base = month };
        yield return new("cadence-change-on-period-start", early, null, [Ch(f, 30m, year)], []) { Base = month };
    }

    public static TheoryData<string> PeriodKeys => new() { "year-2023", "year-2024", "year-2026", "L:2024-01-15", "N:2024-02-29", "L:2024-02-29", "N:2023-06-15", "L:2027-01-01" };

    private static ReportPeriod PeriodOf(string key)
    {
        if (key.StartsWith("L:", StringComparison.Ordinal))
        {
            Assert.True(ReportPeriod.TryParse("last-12-months", D(key[2..]), out var last));
            return last;
        }

        if (key.StartsWith("N:", StringComparison.Ordinal))
        {
            Assert.True(ReportPeriod.TryParse("next-12-months", D(key[2..]), out var next));
            return next;
        }

        Assert.True(ReportPeriod.TryParse(key, Today, out var year));
        return year;
    }

    private static SubscriptionState StateOf(Scenario scenario, Cadence cadence) =>
        // Two price entries never share a date (validation rejects it), so a scenario that lands two on one day keeps the first.
        ChargeTestKit.BuildWithEntries(
            scenario.Start,
            scenario.End,
            9.99m,
            cadence,
            [.. scenario.Changes.Where(c => c.From > scenario.Start).GroupBy(c => c.From).Select(g => g.First())]);

    [Theory]
    [MemberData(nameof(PeriodKeys))]
    public void PeriodCost_matches_an_independent_charge_enumerating_oracle_over_the_scenario_matrix(string key)
    {
        var period = PeriodOf(key);
        var failures = new List<string>();
        var checkedCases = 0;

        void Check(string label, Scenario scenario, Cadence cadence)
        {
            var state = StateOf(scenario, cadence);
            var expected = ChargeTestKit.Oracle(state, period, scenario.Pauses);
            var actual = SubscriptionCalculator.PeriodCost(state, period, scenario.Pauses);
            var dates = ChargeSchedule.Charges(state, period, scenario.Pauses);
            checkedCases++;
            if (expected.Cost != actual.Cost || expected.Days != actual.ChargedDays
                || !expected.Dates.SequenceEqual(dates.Select(c => c.Date)) || !expected.Amounts.SequenceEqual(dates.Select(c => c.Amount)))
            {
                failures.Add($"{key} {label} {scenario.Name}: expected {expected.Cost} / {expected.Days} days / [{string.Join(' ', expected.Dates.Select(ChargeTestKit.Iso))}], "
                    + $"got {actual.Cost} / {actual.ChargedDays} days / [{string.Join(' ', dates.Select(c => ChargeTestKit.Iso(c.Date)))}]");
            }
        }

        foreach (var cadence in Cadences)
        {
            foreach (var scenario in Scenarios(period))
            {
                Check($"{cadence.Unit}x{cadence.Count}", scenario, cadence);
            }
        }

        foreach (var scenario in FixedScenarios(period))
        {
            Check("fixed", scenario, scenario.Base!.Value);
        }

        Assert.True(failures.Count == 0, $"{failures.Count} of {checkedCases} scenarios differ:{Environment.NewLine}{string.Join(Environment.NewLine, failures)}");
    }

    // ---- totals: counting and rounding -----------------------------------------------------------

    private static IReadOnlyList<CurrencyTotal> Totals(ReportPeriod period, params SubscriptionState[] states) =>
        SubscriptionCalculator.Totals(states, period, TestZones.Utc, Today);

    [Fact]
    public void ActiveCount_edges_follow_chargeable_days_in_the_period()
    {
        var june = Window("2026-06-01", "2026-06-30");

        var endedDayBefore = Build(D("2024-01-01"), D("2026-05-31"), 10m);
        var startsDayAfter = Build(D("2026-07-01"), null, 10m);
        var pausedWhole = Build(D("2024-01-01"), null, 10m);
        pausedWhole.PausePeriods.Add(new PausePeriodState { PeriodId = "p", PauseDate = D("2026-05-15"), ResumeDate = D("2026-07-02") });
        var oneDay = Build(D("2026-06-30"), null, 10m);
        var lastDay = Build(D("2024-01-01"), D("2026-06-01"), 10m);

        var total = Assert.Single(Totals(june, endedDayBefore, startsDayAfter, pausedWhole, oneDay, lastDay));
        Assert.Equal(2, total.ActiveCount);
        Assert.Equal(3, Assert.Single(Totals(june, endedDayBefore, pausedWhole, oneDay, lastDay, Build(D("2024-01-01"), null, 10m))).ActiveCount);
    }

    [Fact]
    public void Acceptance_10_an_active_period_with_no_charge_has_a_zero_total_and_still_counts()
    {
        // Yearly 1200 charged on Mar 15: the window Jan 1 - Mar 14 2026 holds 73 chargeable days and no charge.
        var state = Build(D("2025-03-15"), null, 1200m, Cadence.Year);
        var window = Window("2026-01-01", "2026-03-14");
        var charge = Cost(state, window);
        Assert.Equal(Fraction.Zero, charge.Cost);
        Assert.Equal(73, charge.ChargedDays);
        var total = Assert.Single(Totals(window, state));
        Assert.Equal(0.00m, total.Total);
        Assert.Equal(1, total.ActiveCount);
    }

    [Fact]
    public void A_paused_whole_period_contributes_zero()
    {
        var paused = Build(D("2024-01-01"), null, 10m);
        paused.PausePeriods.Add(new PausePeriodState { PeriodId = "p", PauseDate = D("2025-12-31") });
        var total = Assert.Single(Totals(Year2026, paused));
        Assert.Equal(0.00m, total.Total);
        Assert.Equal(0, total.ActiveCount);
    }

    [Fact]
    public void Rounding_happens_once_on_the_sum_not_per_subscription()
    {
        // Each subscription has one yearly 0.004 charge in 2026: each rounds to 0.00, but the pair is 0.008 and rounds to 0.01.
        var a = Build(D("2024-01-01"), null, 0.004m, Cadence.Year);
        var b = Build(D("2024-01-01"), null, 0.004m, Cadence.Year);
        Assert.Equal(0.00m, Money.RoundHalfAwayFromZero(Cost(a, Year2026).Cost, 2));
        var total = Assert.Single(Totals(Year2026, a, b));
        Assert.Equal(0.01m, total.Total);
        Assert.Equal(2, total.ActiveCount);

        // Three of them: each row is 0.00, the sum 0.012 rounds to 0.01.
        var c = Build(D("2024-01-01"), null, 0.004m, Cadence.Year);
        Assert.Equal(0.01m, Assert.Single(Totals(Year2026, a, b, c)).Total);
    }

    [Fact]
    public void MonthlyAverage_comes_from_the_unrounded_total()
    {
        // The exact total is 0.059: rounded it is 0.06, and 0.06 / 12 = 0.005 would round up to 0.01. 0.059 / 12 = 0.0049 is 0.00.
        var state = Build(D("2024-01-01"), null, 0.059m, Cadence.Year);
        var total = Assert.Single(Totals(Year2026, state));
        Assert.Equal(0.06m, total.Total);
        Assert.Equal(0.00m, total.MonthlyAverage);
    }

    [Fact]
    public void Half_is_rounded_away_from_zero()
    {
        var state = Build(D("2024-01-01"), null, 0.005m, Cadence.Year);
        Assert.Equal(0.01m, Assert.Single(Totals(Year2026, state)).Total);
    }

    [Fact]
    public void A_zero_decimal_and_a_three_decimal_currency_round_to_their_minor_unit()
    {
        var yen = Build(D("2024-01-01"), null, 1225m, Cadence.Year);
        yen.Currency = "JPY";
        var jpy = Assert.Single(Totals(Year2026, yen));
        Assert.Equal(0, jpy.MinorUnit);
        Assert.Equal(1225m, jpy.Total);
        Assert.Equal(102m, jpy.MonthlyAverage);  // 1225 / 12 = 102.08

        var dinar = Build(D("2024-01-01"), null, 1.000m, Cadence.Year);
        dinar.Currency = "KWD";
        var kwd = Assert.Single(Totals(Year2026, dinar));
        Assert.Equal(3, kwd.MinorUnit);
        Assert.Equal(1.000m, kwd.Total);
        Assert.Equal(0.083m, kwd.MonthlyAverage); // 1 / 12 = 0.0833
    }

    [Fact]
    public void Currencies_stay_separate_and_removed_subscriptions_are_left_out()
    {
        var dkk = Build(D("2024-01-01"), null, 10m);
        var eur = Build(D("2024-01-01"), null, 10m);
        eur.Currency = "EUR";
        var gone = Build(D("2024-01-01"), null, 10m);
        gone.Removed = true;

        var totals = Totals(Year2026, eur, gone, dkk);
        Assert.Equal(["DKK", "EUR"], totals.Select(t => t.Currency));
        Assert.All(totals, t => Assert.Equal(1, t.ActiveCount));
        Assert.All(totals, t => Assert.Equal(120.00m, t.Total));
    }

    [Fact]
    public void Totals_resolve_legacy_pauses_with_the_household_zone_and_today()
    {
        var history = SubscriptionDecisionTests.Added(SubscriptionDecisionTests.Input(start: "2024-01-01", amount: "100.00"));
        history.WithPaused(new DateTimeOffset(2026, 3, 10, 12, 0, 0, TimeSpan.Zero)).WithResumed(new DateTimeOffset(2026, 3, 20, 12, 0, 0, TimeSpan.Zero));
        var state = SubscriptionState.Rehydrate(history);

        // Copenhagen dates Mar 10 - Mar 20. Charges: Jan 1, Feb 1, Mar 1, then the restart on Mar 20 and the 20th of every month to Dec 20.
        // That is 3 + 10 = 13 charges. A pause shorter than the cadence adds a charge: this is the specified behaviour, not a bug.
        var pauses = state.ResolvePausePeriods(TestZones.Copenhagen, Today);
        Assert.Equal(13, ChargeTestKit.Oracle(state, Year2026, pauses).Dates.Count);
        var total = Assert.Single(SubscriptionCalculator.Totals([state], Year2026, TestZones.Copenhagen, Today));
        Assert.Equal(1300.00m, total.Total);
    }
}
