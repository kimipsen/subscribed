using System.Diagnostics;
using Subscribed.Subscriptions.Domain;
using Xunit;
using static Subscribed.UnitTests.ChargeTestKit;

namespace Subscribed.UnitTests;

public sealed class ChargeScheduleTests
{
    private static readonly DateOnly Today = SubscriptionDecisionTests.Today;
    private static readonly ReportPeriod Year2026 = ReportPeriod.ForYear(2026);
    private static readonly Cadence Monthly = new(Cadence.Month, 1);
    private static readonly Cadence Yearly = new(Cadence.Year, 1);
    private static readonly Cadence Weekly = new(Cadence.Week, 1);

    private static SubscriptionState Monthly100(string start, string? end = null, params Chg[] changes) =>
        BuildWithEntries(D(start), end is null ? null : D(end), 100m, Monthly, changes);

    private static Chg Change(string from, decimal amount, Cadence? cadence = null) => new(D(from), amount, cadence);

    private static string[] Dates(SubscriptionState state, ReportPeriod period, params PausePeriod[] pauses) =>
        [.. ChargeSchedule.Charges(state, period, pauses).Select(c => Iso(c.Date))];

    private static decimal[] Amounts(SubscriptionState state, ReportPeriod period, params PausePeriod[] pauses) =>
        [.. ChargeSchedule.Charges(state, period, pauses).Select(c => c.Amount)];

    private static ReportPeriod Rolling(string kind, string today)
    {
        Assert.True(ReportPeriod.TryParse(kind, D(today), out var period));
        return period;
    }

    private static string[] EveryMonth(int year, int fromMonth, int toMonth, int day) =>
        [.. Enumerable.Range(fromMonth, toMonth - fromMonth + 1).Select(m => Iso(new DateOnly(year, m, Math.Min(day, DateTime.DaysInMonth(year, m)))))];

    // ---- acceptance criteria 1-10 ----------------------------------------------------------------

    [Fact]
    public void AC1_a_price_change_in_the_year_gives_twelve_charges_and_1320()
    {
        var state = Monthly100("2026-01-01", null, Change("2026-07-01", 120m));
        Assert.Equal(EveryMonth(2026, 1, 12, 1), Dates(state, Year2026));
        Assert.Equal([.. Enumerable.Repeat(100m, 6), .. Enumerable.Repeat(120m, 6)], Amounts(state, Year2026));
        Assert.Equal(1320.00m, Assert.Single(SubscriptionCalculator.Totals([state], Year2026, TestZones.Utc, Today)).Total);
    }

    [Fact]
    public void AC2_a_yearly_charge_counts_in_the_year_it_falls_in_and_in_a_rolling_window_holding_its_date()
    {
        var state = BuildWithEntries(D("2025-03-15"), null, 1200m, Yearly);
        Assert.Equal(["2025-03-15"], Dates(state, ReportPeriod.ForYear(2025)));
        Assert.Equal(["2026-03-15"], Dates(state, Year2026));

        // Last 12 months on 2026-03-14 is 2025-03-15 .. 2026-03-14: exactly the first charge.
        var last = Rolling("last-12-months", "2026-03-14");
        Assert.Equal(D("2025-03-15"), last.From);
        Assert.Equal(["2025-03-15"], Dates(state, last));
        Assert.Equal(1200.00m, Assert.Single(SubscriptionCalculator.Totals([state], last, TestZones.Utc, D("2026-03-14"))).Total);
    }

    [Fact]
    public void AC3_a_yearly_charge_late_in_the_year_shows_up_in_the_next_twelve_months()
    {
        var state = BuildWithEntries(D("2025-12-15"), null, 1200m, Yearly);
        Assert.Equal(["2025-12-15"], Dates(state, ReportPeriod.ForYear(2025)));
        Assert.Equal(["2026-12-15"], Dates(state, Year2026));
        var next = Rolling("next-12-months", "2026-12-16");
        Assert.Equal(["2027-12-15"], Dates(state, next));
        Assert.Equal(1200.00m, Assert.Single(SubscriptionCalculator.Totals([state], next, TestZones.Utc, D("2026-12-16"))).Total);
    }

    [Fact]
    public void AC4_month_end_charges_are_anchored_not_chained()
    {
        var state = Monthly100("2026-01-31");
        Assert.Equal(
            ["2026-01-31", "2026-02-28", "2026-03-31", "2026-04-30", "2026-05-31", "2026-06-30", "2026-07-31", "2026-08-31", "2026-09-30", "2026-10-31", "2026-11-30", "2026-12-31"],
            Dates(state, Year2026));
    }

    [Fact]
    public void AC5_a_weekly_subscription_has_53_charges_in_2026()
    {
        var state = BuildWithEntries(D("2026-01-01"), null, 10m, Weekly);
        var charges = ChargeSchedule.Charges(state, Year2026, []);
        Assert.Equal(53, charges.Count);
        Assert.Equal(D("2026-12-31"), charges[^1].Date);
        Assert.Equal(530m, charges.Sum(c => c.Amount));
        Assert.Equal(530.00m, Assert.Single(SubscriptionCalculator.Totals([state], Year2026, TestZones.Utc, Today)).Total);
    }

    [Fact]
    public void AC6_a_pause_skips_its_charges_and_the_resume_date_restarts_the_schedule()
    {
        var state = Monthly100("2026-01-01");
        var dates = Dates(state, Year2026, Pause("2026-03-10", "2026-05-20"));
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-05-20", "2026-06-20", "2026-07-20", "2026-08-20", "2026-09-20", "2026-10-20", "2026-11-20", "2026-12-20"], dates);
        Assert.Equal(1100m, ChargeSchedule.Charges(state, Year2026, [Pause("2026-03-10", "2026-05-20")]).Sum(c => c.Amount));
    }

    [Fact]
    public void AC7_a_cadence_change_on_a_charge_date_replaces_that_charge()
    {
        var state = Monthly100("2026-01-01", null, Change("2026-07-01", 1000m, Yearly));
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-04-01", "2026-05-01", "2026-06-01", "2026-07-01"], Dates(state, Year2026));
        Assert.Equal([100m, 100m, 100m, 100m, 100m, 100m, 1000m], Amounts(state, Year2026));
        Assert.Equal(1600m, Amounts(state, Year2026).Sum());
    }

    [Fact]
    public void AC8_the_end_date_is_inclusive_and_the_next_day_has_no_charge()
    {
        var state = Monthly100("2026-01-01", "2026-06-01");
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-04-01", "2026-05-01", "2026-06-01"], Dates(state, Year2026));
        Assert.Equal(["2026-06-01"], Dates(state, Window("2026-06-01", "2026-06-01")));
        Assert.Empty(Dates(state, Window("2026-06-02", "2026-12-31")));

        // An end date that is not a charge date drops no earlier charge.
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01"], Dates(Monthly100("2026-01-01", "2026-03-31"), Year2026));
    }

    [Fact]
    public void AC9_an_open_pause_has_no_charge_on_or_after_its_date_even_in_the_forecast()
    {
        var state = Monthly100("2024-01-01");
        var next = Rolling("next-12-months", "2026-11-13");
        Assert.Empty(Dates(state, next, Pause("2026-11-13", null)));
        Assert.Equal(["2026-12-01", "2027-01-01"], Dates(state, next, Pause("2027-01-15", null)));
    }

    [Fact]
    public void AC10_a_period_without_a_charge_still_has_chargeable_days()
    {
        var state = BuildWithEntries(D("2025-03-15"), null, 1200m, Yearly);
        var window = Window("2026-01-01", "2026-03-14");
        Assert.Empty(Dates(state, window));
        var charge = SubscriptionCalculator.PeriodCost(state, window, []);
        Assert.Equal(Fraction.Zero, charge.Cost);
        Assert.True(charge.ChargedDays > 0);
    }

    // ---- restart precedence P1-P12 ---------------------------------------------------------------

    [Fact]
    public void P1_no_charge_falls_on_a_paused_day_and_the_pause_wins_over_a_scheduled_charge()
    {
        var state = Monthly100("2026-01-01");
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-15", "2026-04-15"], Dates(state, Window("2026-01-01", "2026-04-30"), Pause("2026-03-01", "2026-03-15")));
    }

    [Fact]
    public void P2_the_resume_date_is_charged_with_the_cadence_in_effect_however_long_ago_it_started()
    {
        // The yearly entry took effect on Feb 15, before the pause: the resume date restarts a yearly schedule.
        var state = Monthly100("2026-01-01", null, Change("2026-02-15", 1200m, Yearly));
        var pause = Pause("2026-03-01", "2026-06-10");
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-02-15", "2026-06-10"], Dates(state, Year2026, pause));
        Assert.Equal([100m, 100m, 1200m, 1200m], Amounts(state, Year2026, pause));
        Assert.Equal(["2027-06-10"], Dates(state, ReportPeriod.ForYear(2027), pause));
    }

    [Fact]
    public void P3_a_price_entry_on_the_resume_date_gives_one_charge_at_that_amount()
    {
        var pause = Pause("2026-03-10", "2026-05-01");
        var sameCadence = Monthly100("2026-01-01", null, Change("2026-05-01", 200m));
        var window = Window("2026-01-01", "2026-06-30");
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-05-01", "2026-06-01"], Dates(sameCadence, window, pause));
        Assert.Equal([100m, 100m, 100m, 200m, 200m], Amounts(sameCadence, window, pause));

        var otherCadence = Monthly100("2026-01-01", null, Change("2026-05-01", 1200m, Yearly));
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-05-01"], Dates(otherCadence, Year2026, pause));
        Assert.Equal(1200m, Assert.Single(ChargeSchedule.Charges(otherCadence, Year2026, [pause]), c => c.Date == D("2026-05-01")).Amount);
    }

    [Fact]
    public void P4_a_cadence_change_inside_a_pause_produces_no_charge_and_the_resume_restarts_with_it()
    {
        var state = Monthly100("2026-01-01", null, Change("2026-04-15", 1200m, Yearly));
        var pause = Pause("2026-04-01", "2026-06-10");
        var window = Window("2026-01-01", "2027-12-31");
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-06-10", "2027-06-10"], Dates(state, window, pause));
        Assert.DoesNotContain("2026-04-15", Dates(state, window, pause));
    }

    [Fact]
    public void P5_a_cadence_change_on_a_day_the_old_schedule_would_charge_gives_one_charge_only()
    {
        var state = Monthly100("2026-01-01", null, Change("2026-07-01", 1000m, Yearly));
        var onJuly1 = ChargeSchedule.Charges(state, Window("2026-07-01", "2026-07-01"), []);
        Assert.Equal(new Charge(D("2026-07-01"), 1000m), Assert.Single(onJuly1));
    }

    [Fact]
    public void P6_a_same_cadence_price_change_keeps_the_dates_and_changes_the_amount()
    {
        var state = Monthly100("2026-01-31", null, Change("2026-03-15", 200m));
        var window = Window("2026-01-01", "2026-04-30");
        Assert.Equal(["2026-01-31", "2026-02-28", "2026-03-31", "2026-04-30"], Dates(state, window));
        Assert.Equal([100m, 100m, 200m, 200m], Amounts(state, window));
    }

    [Fact]
    public void P7_a_resume_on_the_day_the_next_pause_starts_gives_no_restart_charge()
    {
        var state = Monthly100("2026-01-01");
        var dates = Dates(state, Window("2026-01-01", "2026-06-30"), Pause("2026-03-01", "2026-04-01", "a"), Pause("2026-04-01", "2026-05-10", "b"));
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-05-10", "2026-06-10"], dates);
    }

    [Fact]
    public void P8_a_start_date_inside_a_pause_has_its_first_charge_on_the_resume_date()
    {
        var state = Monthly100("2026-03-01");
        var dates = Dates(state, Year2026, Pause("2026-02-15", "2026-04-10"));
        Assert.Equal(["2026-04-10", "2026-05-10", "2026-06-10", "2026-07-10", "2026-08-10", "2026-09-10", "2026-10-10", "2026-11-10", "2026-12-10"], dates);
    }

    [Fact]
    public void P9_a_pause_before_the_start_or_a_resume_on_or_before_it_changes_nothing()
    {
        var plain = Dates(Monthly100("2026-03-15"), Year2026);
        Assert.Equal("2026-03-15", plain[0]);
        Assert.Equal(plain, Dates(Monthly100("2026-03-15"), Year2026, Pause("2026-01-10", "2026-02-20")));
        Assert.Equal(plain, Dates(Monthly100("2026-03-15"), Year2026, Pause("2026-02-01", "2026-03-15")));
        Assert.Equal(plain, Dates(Monthly100("2026-03-15"), Year2026, Pause("2026-03-01", "2026-03-15"), Pause("2025-12-01", "2026-01-01", "q")));
    }

    [Fact]
    public void P10_a_pause_or_a_resume_after_the_end_date_changes_nothing()
    {
        var state = Monthly100("2026-01-01", "2026-03-15");
        var plain = Dates(state, Year2026);
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01"], plain);
        Assert.Equal(plain, Dates(state, Year2026, Pause("2026-04-01", "2026-05-01")));
        Assert.Equal(plain, Dates(state, Year2026, Pause("2026-03-10", "2026-04-10")));
        Assert.Equal(["2026-01-01", "2026-02-01"], Dates(state, Year2026, Pause("2026-02-20", "2026-04-10")));
    }

    [Fact]
    public void P11_an_open_pause_has_no_charge_on_or_after_its_date()
    {
        var state = Monthly100("2026-01-01");
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-04-01", "2026-05-01"], Dates(state, Year2026, Pause("2026-05-15", null)));
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-04-01"], Dates(state, Year2026, Pause("2026-05-01", null)));
        Assert.Empty(Dates(state, Window("2026-06-01", "2027-05-31"), Pause("2026-05-01", null)));
    }

    [Fact]
    public void P12_a_cadence_change_on_the_pause_date_is_paused_and_the_resume_restarts()
    {
        var state = Monthly100("2026-01-01", null, Change("2026-04-01", 1200m, Yearly));
        var pause = Pause("2026-04-01", "2026-08-20");
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-08-20"], Dates(state, Year2026, pause));
        Assert.Equal(1200m, ChargeSchedule.Charges(state, Year2026, [pause])[^1].Amount);
    }

    // ---- leap years, skip-ahead and extreme years ------------------------------------------------

    [Fact]
    public void A_month_end_anchor_clamps_to_the_month_length_including_february_in_a_leap_year()
    {
        Assert.Equal(
            ["2024-01-31", "2024-02-29", "2024-03-31", "2024-04-30", "2024-05-31", "2024-06-30", "2024-07-31", "2024-08-31", "2024-09-30", "2024-10-31", "2024-11-30", "2024-12-31"],
            Dates(Monthly100("2024-01-31"), ReportPeriod.ForYear(2024)));
        Assert.Equal("2023-02-28", Dates(Monthly100("2023-01-31"), ReportPeriod.ForYear(2023))[1]);
    }

    [Fact]
    public void A_yearly_charge_on_the_leap_day_is_counted_from_the_anchor_so_the_next_leap_year_is_the_29th_again()
    {
        var state = BuildWithEntries(D("2024-02-29"), null, 100m, Yearly);
        Assert.Equal(["2024-02-29", "2025-02-28", "2026-02-28", "2027-02-28", "2028-02-29"], Dates(state, Window("2024-01-01", "2028-12-31")));
    }

    [Fact]
    public void Bi_monthly_and_quarterly_cadences_from_the_31st_clamp_without_drifting()
    {
        Assert.Equal(
            ["2026-01-31", "2026-03-31", "2026-05-31", "2026-07-31", "2026-09-30", "2026-11-30"],
            Dates(BuildWithEntries(D("2026-01-31"), null, 100m, new Cadence(Cadence.Month, 2)), Year2026));
        Assert.Equal(
            ["2026-01-31", "2026-04-30", "2026-07-31", "2026-10-31"],
            Dates(BuildWithEntries(D("2026-01-31"), null, 100m, new Cadence(Cadence.Month, 3)), Year2026));
        Assert.Equal(
            ["2026-08-31", "2026-11-30", "2027-02-28", "2027-05-31"],
            Dates(BuildWithEntries(D("2026-08-31"), null, 100m, new Cadence(Cadence.Month, 3)), Window("2026-01-01", "2027-06-30")));
    }

    [Fact]
    public void A_window_starting_in_the_middle_of_a_run_gets_the_same_dates_as_counting_from_the_anchor()
    {
        var quarterly = BuildWithEntries(D("2020-01-15"), null, 100m, new Cadence(Cadence.Month, 3));
        Assert.Equal(["2026-04-15", "2026-07-15", "2026-10-15"], Dates(quarterly, Window("2026-02-01", "2026-11-30")));

        var biYearly = BuildWithEntries(D("2021-03-10"), null, 100m, new Cadence(Cadence.Year, 2));
        Assert.Equal(["2027-03-10"], Dates(biYearly, Window("2026-06-01", "2027-12-31")));
        Assert.Empty(Dates(biYearly, Window("2025-06-01", "2026-12-31")));

        var fortnightly = BuildWithEntries(D("2026-01-01"), null, 100m, new Cadence(Cadence.Week, 2));
        Assert.Equal(["2026-02-12", "2026-02-26", "2026-03-12"], Dates(fortnightly, Window("2026-02-05", "2026-03-20")));
    }

    [Fact]
    public void The_extreme_years_give_one_charge_and_no_exception()
    {
        Assert.Equal(["9999-03-01"], Dates(BuildWithEntries(D("9999-03-01"), null, 100m, Yearly), ReportPeriod.ForYear(9999)));
        Assert.Equal(["9999-12-31"], Dates(Monthly100("9999-12-31"), ReportPeriod.ForYear(9999)));
        Assert.Equal(["9999-11-30", "9999-12-30"], Dates(Monthly100("9999-11-30"), ReportPeriod.ForYear(9999)));
        Assert.Equal(["9999-12-31"], Dates(BuildWithEntries(D("9999-12-24"), null, 100m, Weekly), ReportPeriod.ForYear(9999)).TakeLast(1));
        Assert.Equal(["1900-01-01"], Dates(Monthly100("1900-01-01"), ReportPeriod.ForYear(1900)).Take(1));
    }

    [Fact]
    public void ChargeDate_counts_from_the_anchor_and_returns_null_past_the_last_date_or_for_a_negative_k()
    {
        Assert.Equal(D("2026-03-31"), ChargeSchedule.ChargeDate(D("2026-01-31"), Monthly, 2));
        Assert.Equal(D("2026-02-28"), ChargeSchedule.ChargeDate(D("2026-01-31"), Monthly, 1));
        Assert.Equal(D("2025-02-28"), ChargeSchedule.ChargeDate(D("2024-02-29"), Yearly, 1));
        Assert.Equal(D("2028-02-29"), ChargeSchedule.ChargeDate(D("2024-02-29"), Yearly, 4));
        Assert.Equal(D("2026-01-15"), ChargeSchedule.ChargeDate(D("2026-01-01"), new Cadence(Cadence.Week, 2), 1));
        Assert.Equal(D("2026-01-01"), ChargeSchedule.ChargeDate(D("2026-01-01"), Weekly, 0));
        Assert.Equal(D("9999-12-31"), ChargeSchedule.ChargeDate(D("9999-12-24"), Weekly, 1));
        Assert.Null(ChargeSchedule.ChargeDate(D("9999-12-31"), Weekly, 1));
        Assert.Null(ChargeSchedule.ChargeDate(D("9999-12-31"), Monthly, 1));
        Assert.Null(ChargeSchedule.ChargeDate(D("9999-03-01"), Yearly, 1));
        Assert.Null(ChargeSchedule.ChargeDate(D("2026-01-01"), Monthly, int.MaxValue));
        Assert.Null(ChargeSchedule.ChargeDate(D("2026-01-01"), Yearly, -1));
    }

    // ---- invalid cadences: termination guarantee (5.2a) ------------------------------------------

    /// <summary>Runs <paramref name="action"/> under a hard time limit so a regression fails the test instead of hanging the run.</summary>
    private static void Bounded(Action action)
    {
        var task = Task.Run(action);
        Assert.True(task.Wait(TimeSpan.FromSeconds(5)), "the charge schedule did not terminate within 5 seconds");
    }

    public static TheoryData<string?, int> InvalidCadences => new()
    {
        { Cadence.Week, 0 },
        { Cadence.Month, 0 },
        { Cadence.Year, 0 },
        { Cadence.Week, -1 },
        { Cadence.Month, -3 },
        { Cadence.Week, Cadence.MaxCount + 1 },
        { Cadence.Month, 100 },
        { Cadence.Year, int.MaxValue },
        { null, 0 },
        { "day", 1 },
        { "WEEK", 1 },
        { "", 1 },
    };

    [Theory]
    [MemberData(nameof(InvalidCadences))]
    public void An_invalid_cadence_terminates_with_no_charges_and_no_exception(string? unit, int count)
    {
        var cadence = new Cadence(unit!, count);
        var state = BuildWithEntries(D("2026-01-01"), null, 100m, cadence);
        Assert.False(ChargeSchedule.IsValid(cadence));
        Bounded(() =>
        {
            Assert.Empty(ChargeSchedule.Charges(state, Year2026, []));
            Assert.Empty(ChargeSchedule.Charges(state, ReportPeriod.ForYear(9999), [Pause("9999-02-01", "9999-03-01")]));
            Assert.Empty(ChargeSchedule.Charges(state, Window("1900-01-01", "9999-12-31"), []));
            foreach (var k in new[] { 0, 1, 5, 1000 })
            {
                Assert.Null(ChargeSchedule.ChargeDate(D("2026-01-01"), cadence, k));
            }
        });
    }

    [Fact]
    public void IsValid_accepts_week_month_and_year_with_one_to_the_maximum_count()
    {
        foreach (var unit in new[] { Cadence.Week, Cadence.Month, Cadence.Year })
        {
            Assert.True(ChargeSchedule.IsValid(new Cadence(unit, 1)));
            Assert.True(ChargeSchedule.IsValid(new Cadence(unit, Cadence.MaxCount)));
            Assert.False(ChargeSchedule.IsValid(new Cadence(unit, 0)));
            Assert.False(ChargeSchedule.IsValid(new Cadence(unit, Cadence.MaxCount + 1)));
        }

        Assert.False(ChargeSchedule.IsValid(default));
    }

    [Fact]
    public void An_invalid_first_cadence_does_not_poison_a_later_valid_run()
    {
        var state = BuildWithEntries(D("2026-01-01"), null, 100m, new Cadence(Cadence.Week, 0), new Chg(D("2026-04-15"), 50m, Monthly));
        Bounded(() => Assert.Equal(
            ["2026-04-15", "2026-05-15", "2026-06-15", "2026-07-15", "2026-08-15", "2026-09-15", "2026-10-15", "2026-11-15", "2026-12-15"],
            Dates(state, Year2026)));

        // And the other way round: a valid run followed by an invalid one stops at the change.
        var reverse = BuildWithEntries(D("2026-01-01"), null, 100m, Monthly, new Chg(D("2026-03-10"), 50m, new Cadence(Cadence.Month, 0)));
        Bounded(() => Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01"], Dates(reverse, Year2026)));
    }

    [Fact]
    public void An_invalid_cadence_costs_zero_but_stays_active_and_a_valid_subscription_is_still_summed()
    {
        var invalid = BuildWithEntries(D("2024-01-01"), null, 100m, new Cadence(Cadence.Month, 0));
        var valid = Monthly100("2024-01-01");
        Bounded(() =>
        {
            var charge = SubscriptionCalculator.PeriodCost(invalid, Year2026, []);
            Assert.Equal(Fraction.Zero, charge.Cost);
            Assert.Equal(365, charge.ChargedDays);

            var total = Assert.Single(SubscriptionCalculator.Totals([invalid, valid], Year2026, TestZones.Utc, Today));
            Assert.Equal(1200.00m, total.Total);
            Assert.Equal(2, total.ActiveCount);
        });
    }

    // ---- additional edge cases (5.2b) ------------------------------------------------------------

    [Fact]
    public void A_same_cadence_price_entry_on_a_charge_date_applies_to_that_charge()
    {
        var state = Monthly100("2026-01-01", null, Change("2026-03-01", 200m));
        var window = Window("2026-01-01", "2026-04-30");
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-04-01"], Dates(state, window));
        Assert.Equal([100m, 100m, 200m, 200m], Amounts(state, window));
    }

    [Fact]
    public void The_same_unit_with_another_count_restarts_the_schedule_on_the_entry_date()
    {
        var monthToQuarter = Monthly100("2026-01-01", null, Change("2026-04-15", 100m, new Cadence(Cadence.Month, 3)));
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-04-01", "2026-04-15", "2026-07-15", "2026-10-15"], Dates(monthToQuarter, Year2026));

        var yearToTwoYears = BuildWithEntries(D("2020-02-10"), null, 100m, Yearly, new Chg(D("2022-06-01"), 100m, new Cadence(Cadence.Year, 2)));
        Assert.Equal(
            ["2020-02-10", "2021-02-10", "2022-02-10", "2022-06-01", "2024-06-01", "2026-06-01"],
            Dates(yearToTwoYears, Window("2020-01-01", "2026-12-31")));
    }

    [Fact]
    public void A_unit_change_in_either_direction_restarts_on_the_effective_date()
    {
        var monthToYear = Monthly100("2026-01-01", null, Change("2026-03-10", 100m, Yearly));
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-03-01", "2026-03-10", "2027-03-10"], Dates(monthToYear, Window("2026-01-01", "2027-12-31")));

        var yearToMonth = BuildWithEntries(D("2024-05-20"), null, 100m, Yearly, new Chg(D("2025-02-10"), 100m, Monthly));
        Assert.Equal(["2024-05-20", "2025-02-10", "2025-03-10", "2025-04-10", "2025-05-10"], Dates(yearToMonth, Window("2024-01-01", "2025-05-31")));

        var weekToMonth = BuildWithEntries(D("2026-01-05"), null, 100m, Weekly, new Chg(D("2026-01-20"), 100m, Monthly));
        Assert.Equal(["2026-01-05", "2026-01-12", "2026-01-19", "2026-01-20", "2026-02-20", "2026-03-20"], Dates(weekToMonth, Window("2026-01-01", "2026-03-31")));

        var monthToWeek = Monthly100("2026-01-01", null, Change("2026-02-10", 100m, Weekly));
        Assert.Equal(["2026-01-01", "2026-02-01", "2026-02-10", "2026-02-17", "2026-02-24", "2026-03-03"], Dates(monthToWeek, Window("2026-01-01", "2026-03-05")));
    }

    [Fact]
    public void A_cadence_sequence_A_B_A_anchors_each_run_on_its_own_date()
    {
        var state = Monthly100("2026-01-01", null, Change("2026-04-15", 1200m, Yearly), Change("2026-09-10", 100m, Monthly));
        var window = Window("2026-01-01", "2026-12-31");
        Assert.Equal(
            ["2026-01-01", "2026-02-01", "2026-03-01", "2026-04-01", "2026-04-15", "2026-09-10", "2026-10-10", "2026-11-10", "2026-12-10"],
            Dates(state, window));
        Assert.Equal([100m, 100m, 100m, 100m, 1200m, 100m, 100m, 100m, 100m], Amounts(state, window));
    }

    [Fact]
    public void A_resume_date_at_or_before_the_start_date_gives_no_second_restart_charge()
    {
        // Start on the 15th: a restart on the start date itself must not add a second charge there.
        var plain = Dates(Monthly100("2026-03-15"), Year2026);
        var resumeOnStart = ChargeSchedule.Charges(Monthly100("2026-03-15"), Year2026, [Pause("2026-03-01", "2026-03-15")]);
        Assert.Single(resumeOnStart, c => c.Date == D("2026-03-15"));
        Assert.Equal(plain, resumeOnStart.Select(c => Iso(c.Date)));
        var resumeBeforeStart = ChargeSchedule.Charges(Monthly100("2026-03-15"), Year2026, [Pause("2026-01-10", "2026-02-20")]);
        Assert.Equal(plain, resumeBeforeStart.Select(c => Iso(c.Date)));
    }

    // ---- bounded work (5.2b) ---------------------------------------------------------------------

    private static (IReadOnlyList<Charge> Charges, int Calls) Probe(SubscriptionState state, ReportPeriod period)
    {
        var calls = 0;
        var charges = ChargeSchedule.Charges(state, period, [], () => calls++);
        return (charges, calls);
    }

    [Fact]
    public void A_weekly_subscription_from_1900_is_cheap_and_matches_an_unoptimised_count()
    {
        var anchor = D("1900-01-01");
        var state = BuildWithEntries(anchor, null, 10m, Weekly);
        var expected = new List<DateOnly>();
        for (var day = anchor; day <= D("2026-12-31"); day = day.AddDays(7))
        {
            if (day >= D("2026-01-01"))
            {
                expected.Add(day);
            }
        }

        var stopwatch = Stopwatch.StartNew();
        var (charges, calls) = Probe(state, Year2026);
        stopwatch.Stop();
        Assert.Equal(expected, [.. charges.Select(c => c.Date)]);
        Assert.True(calls <= charges.Count + 5, $"{calls} ChargeDate calls for {charges.Count} charges");
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"took {stopwatch.Elapsed}");
    }

    [Fact]
    public void A_quarterly_and_a_two_yearly_subscription_from_1900_skip_ahead_too()
    {
        var quarterly = BuildWithEntries(D("1900-01-31"), null, 10m, new Cadence(Cadence.Month, 3));
        var expectedQuarterly = new List<DateOnly>();
        for (var k = 0; ; k++)
        {
            var day = D("1900-01-31").AddMonths(3 * k);
            if (day > D("2026-12-31"))
            {
                break;
            }

            if (day >= D("2026-01-01"))
            {
                expectedQuarterly.Add(day);
            }
        }

        var (quarterlyCharges, quarterlyCalls) = Probe(quarterly, Year2026);
        Assert.Equal(expectedQuarterly, [.. quarterlyCharges.Select(c => c.Date)]);
        Assert.True(quarterlyCalls <= quarterlyCharges.Count + 5, $"{quarterlyCalls} ChargeDate calls for {quarterlyCharges.Count} charges");

        var biYearly = BuildWithEntries(D("1900-02-28"), null, 10m, new Cadence(Cadence.Year, 2));
        var (yearlyCharges, yearlyCalls) = Probe(biYearly, Year2026);
        Assert.Equal(["2026-02-28"], [.. yearlyCharges.Select(c => Iso(c.Date))]);
        Assert.True(yearlyCalls <= yearlyCharges.Count + 5, $"{yearlyCalls} ChargeDate calls for {yearlyCharges.Count} charges");
    }

    [Fact]
    public void A_yearly_subscription_in_9999_stays_at_a_handful_of_calls()
    {
        var (charges, calls) = Probe(BuildWithEntries(D("1900-03-01"), null, 10m, Yearly), ReportPeriod.ForYear(9999));
        Assert.Equal(["9999-03-01"], [.. charges.Select(c => Iso(c.Date))]);
        Assert.True(calls <= 6, $"{calls} ChargeDate calls");

        var (monthly, monthlyCalls) = Probe(Monthly100("9999-01-31"), ReportPeriod.ForYear(9999));
        Assert.Equal(12, monthly.Count);
        Assert.True(monthlyCalls <= 12 + 5, $"{monthlyCalls} ChargeDate calls");
    }

    [Fact]
    public void Only_the_charge_dates_in_the_window_are_evaluated_for_a_busy_schedule()
    {
        var state = Monthly100("2000-01-31", null, Change("2010-05-10", 120m, Weekly), Change("2020-06-01", 100m, Monthly));
        var (charges, calls) = Probe(state, Year2026);
        Assert.Equal(12, charges.Count);
        Assert.True(calls <= charges.Count + 5, $"{calls} ChargeDate calls for {charges.Count} charges");
    }
}
