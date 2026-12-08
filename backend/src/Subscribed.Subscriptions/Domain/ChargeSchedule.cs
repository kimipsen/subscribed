namespace Subscribed.Subscriptions.Domain;

/// <summary>One charge: the date it falls on and the plain price amount charged.</summary>
public sealed record Charge(DateOnly Date, decimal Amount);

/// <summary>
/// The charges of a subscription: pure and exception-free. The first charge is on the start date, then one every cadence, always
/// counted from an anchor date (never chained), so month ends clamp without drifting. A cadence change and a resume date restart the
/// schedule on their own date; a same-cadence price change only changes the amount. No charge falls on a paused day.
/// </summary>
public static class ChargeSchedule
{
    /// <summary>The charges whose date is inside <paramref name="period"/> (both ends inclusive), in date order.</summary>
    public static IReadOnlyList<Charge> Charges(SubscriptionState state, ReportPeriod period, IReadOnlyList<PausePeriod> pauses)
        => Charges(state, period, pauses, null);

    /// <summary>
    /// The date of charge <paramref name="k"/> (k &gt;= 0) counted from <paramref name="anchor"/>, or null when it is past
    /// <see cref="DateOnly.MaxValue"/> or when the cadence is invalid (see <see cref="IsValid"/>). Never throws, never divides by zero.
    /// </summary>
    internal static DateOnly? ChargeDate(DateOnly anchor, Cadence cadence, int k)
    {
        if (k < 0 || !IsValid(cadence))
        {
            return null;
        }

        long step = cadence.Count;
        switch (cadence.Unit)
        {
            case Cadence.Week:
                {
                    var dayNumber = anchor.DayNumber + (7 * step * k);
                    return dayNumber > DateOnly.MaxValue.DayNumber ? null : DateOnly.FromDayNumber((int)dayNumber);
                }

            case Cadence.Month:
                {
                    var index = (anchor.Year * 12L) + (anchor.Month - 1) + (step * k);
                    var year = index / 12;
                    if (year > DateOnly.MaxValue.Year)
                    {
                        return null;
                    }

                    var month = (int)(index % 12) + 1;
                    return new DateOnly((int)year, month, Math.Min(anchor.Day, DateTime.DaysInMonth((int)year, month)));
                }

            default:
                {
                    var year = anchor.Year + (step * k);
                    if (year > DateOnly.MaxValue.Year)
                    {
                        return null;
                    }

                    return new DateOnly((int)year, anchor.Month, Math.Min(anchor.Day, DateTime.DaysInMonth((int)year, anchor.Month)));
                }
        }
    }

    /// <summary>
    /// True when the unit is exactly week, month or year (ordinal) and the count is 1..<see cref="Cadence.MaxCount"/>.
    /// <c>default(Cadence)</c>, an unknown unit and an out-of-range count are invalid.
    /// </summary>
    public static bool IsValid(Cadence cadence) => Cadence.IsValidUnit(cadence.Unit) && Cadence.IsValidCount(cadence.Count);

    /// <summary>The same as the public overload; <paramref name="chargeDateProbe"/> is called once per <see cref="ChargeDate"/> evaluation (a test seam).</summary>
    internal static IReadOnlyList<Charge> Charges(SubscriptionState state, ReportPeriod period, IReadOnlyList<PausePeriod> pauses, Action? chargeDateProbe)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(period);
        ArgumentNullException.ThrowIfNull(pauses);
        var lo = period.From > state.StartDate ? period.From : state.StartDate;
        var hi = state.EndDate is { } end && end < period.To ? end : period.To;
        var result = new List<Charge>();
        if (lo > hi)
        {
            return result;
        }

        var entries = state.Entries.OrderBy(e => e.EffectiveFrom).ToList();
        var anchors = new SortedSet<DateOnly> { state.StartDate };
        for (var i = 1; i < entries.Count; i++)
        {
            if (entries[i].Cadence != entries[i - 1].Cadence)
            {
                AddAnchor(anchors, entries[i].EffectiveFrom, state.StartDate, hi);
            }
        }

        foreach (var p in pauses)
        {
            if (p.ResumeDate is { } resume)
            {
                AddAnchor(anchors, resume, state.StartDate, hi);
            }
        }

        var ordered = anchors.ToList();
        var windowDays = (long)hi.DayNumber - lo.DayNumber + 1;
        for (var i = 0; i < ordered.Count; i++)
        {
            var anchor = ordered[i];
            var runLast = i + 1 < ordered.Count ? ordered[i + 1].AddDays(-1) : hi;
            if (runLast < lo || SubscriptionCalculator.IsPausedOn(pauses, anchor))
            {
                continue;
            }

            var firstPauseAfter = pauses.Where(p => p.PauseDate > anchor).Select(p => (DateOnly?)p.PauseDate).Min();
            if (firstPauseAfter is { } pauseDate && pauseDate.AddDays(-1) < runLast)
            {
                runLast = pauseDate.AddDays(-1);
            }

            var cadence = (SubscriptionCalculator.PriceInEffect(state, anchor) ?? entries[0]).Cadence;
            if (!IsValid(cadence))
            {
                continue;
            }

            var k = FirstCandidate(anchor, cadence, lo);
            for (var steps = 0L; steps <= windowDays + 4; steps++, k++)
            {
                chargeDateProbe?.Invoke();
                if (ChargeDate(anchor, cadence, k) is not { } date || date > runLast)
                {
                    break;
                }

                if (date >= lo)
                {
                    result.Add(new Charge(date, (SubscriptionCalculator.PriceInEffect(state, date) ?? entries[0]).Amount));
                }
            }
        }

        return result;
    }

    private static void AddAnchor(SortedSet<DateOnly> anchors, DateOnly day, DateOnly start, DateOnly hi)
    {
        if (day > start && day <= hi)
        {
            anchors.Add(day);
        }
    }

    /// <summary>A conservative first k: its date is never after <paramref name="lo"/> unless k is 0, so no charge in the window is skipped.</summary>
    private static int FirstCandidate(DateOnly anchor, Cadence cadence, DateOnly lo)
    {
        if (lo <= anchor)
        {
            return 0;
        }

        long k = cadence.Unit switch
        {
            Cadence.Week => ((long)lo.DayNumber - anchor.DayNumber) / (7L * cadence.Count),
            Cadence.Month => ((((lo.Year - anchor.Year) * 12L) + lo.Month - anchor.Month) / cadence.Count) - 1,
            _ => ((lo.Year - anchor.Year) / (long)cadence.Count) - 1,
        };
        return (int)Math.Max(0, k);
    }
}
