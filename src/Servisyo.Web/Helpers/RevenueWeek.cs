namespace Servisyo.Web.Helpers;

/// The provider's "Weekly Revenue" week: Monday 12:00 AM to Sunday 11:59:59 PM, Philippine time (UTC+8, no daylight
/// saving). Nothing is deleted when a week ends: the dashboard simply adds up the Completed bookings whose COMPLETED_AT
/// falls inside the current week, so at Monday 12:00 AM the total is ₱0 again until a job is completed.
public static class RevenueWeek
{
    /// Monday 00:00 of the week that contains this Cebu wall-clock time.
    public static DateTime StartOf(DateTime manilaNow)
    {
        var daysSinceMonday = ((int)manilaNow.DayOfWeek + 6) % 7;   // Monday 0, Tuesday 1, ... Sunday 6
        return manilaNow.Date.AddDays(-daysSinceMonday);
    }

    /// The week as UTC times, the way COMPLETED_AT is stored: from Monday 00:00 (included) to the next Monday 00:00
    /// (not included), so Sunday 11:59:59.999 PM still counts.
    public static (DateTime FromUtc, DateTime ToUtc) UtcRange(DateTime manilaNow)
    {
        var start = StartOf(manilaNow);
        var fromUtc = DateTime.SpecifyKind(start - PhilippineTime.Offset, DateTimeKind.Utc);
        return (fromUtc, fromUtc.AddDays(7));
    }

    /// Whole seconds until the next Monday 00:00 (at least 1), so an open dashboard can redraw itself at the reset.
    public static int SecondsUntilReset(DateTime manilaNow)
    {
        var next = StartOf(manilaNow).AddDays(7);
        return (int)Math.Max(1, Math.Ceiling((next - manilaNow).TotalSeconds));
    }
}
