using System.Globalization;
using Servisyo.Web.Models;
using Servisyo.Web.ViewModels;

namespace Servisyo.Web.Services;

/// One booking, as the report reads it (v2.16 report enhancements). Date and time are the service's, in Cebu time.
public record ReportBookingRow(int BookingId, DateOnly Date, TimeOnly Time, string Status, string PaymentStatus, decimal TotalFee,
    int ProviderId, string ProviderName, string? Business, decimal? AvgRating, int ReviewCount)
{
    public bool IsPaid => PaymentStatus == PaymentStatuses.Paid;
}

/// One booked service (a BOOKING_SERVICES row) with its booking's date, status and payment, its category and its price.
public record ReportLineRow(DateOnly Date, string Status, string PaymentStatus, string Category, decimal Price)
{
    public bool IsPaid => PaymentStatus == PaymentStatuses.Paid;
}

/// The Matrix report and the Dashboard's top providers, worked out from the rows above (nothing is stored).
///  - "times booked" (the category matrices) counts every booked service, whatever the booking's status, like the
///    Dashboard's In-Demand Services; its revenue is the price of the booked services of PAID bookings, so the revenue of
///    a month's column adds up to that month's revenue (a booking's total fee is the sum of its services' prices);
///  - "bookings" (Day x Time, Provider x Month, top providers) counts bookings, whatever their status; revenue = the total
///    fee of the paid ones.
public static class ReportMatrices
{
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    public static readonly IReadOnlyList<string> StatusOrder = new[]
    {
        BookingStatuses.Pending, BookingStatuses.Accepted, BookingStatuses.InProgress,
        BookingStatuses.Completed, BookingStatuses.Cancelled, BookingStatuses.Rejected
    };

    public static readonly IReadOnlyList<string> SlotNames = new[] { "Morning", "Noon", "Afternoon", "Evening" };
    public static readonly IReadOnlyList<string?> SlotTimes = new string?[] { "before 11 AM", "11 AM – 1 PM", "1 PM – 5 PM", "5 PM onward" };

    /// The time slot of a start time: Morning (before 11:00), Noon (11:00 - 12:59), Afternoon (13:00 - 16:59), Evening (17:00 on).
    public static int Slot(TimeOnly start) =>
        start < new TimeOnly(11, 0) ? 0 : start < new TimeOnly(13, 0) ? 1 : start < new TimeOnly(17, 0) ? 2 : 3;

    /// Monday first.
    private static readonly DayOfWeek[] Days =
        { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };

    private static string MonthText(DateOnly m) => m.ToString("MMM yyyy", En);

    private static ReportMatrixCell CellOf(IEnumerable<ReportLineRow> lines)
    {
        var list = lines as ICollection<ReportLineRow> ?? lines.ToList();
        return new(list.Count, list.Where(l => l.IsPaid).Sum(l => l.Price));
    }

    private static ReportMatrixCell CellOf(IEnumerable<ReportBookingRow> bookings)
    {
        var list = bookings as ICollection<ReportBookingRow> ?? bookings.ToList();
        return new(list.Count, list.Where(b => b.IsPaid).Sum(b => b.TotalFee));
    }

    /// Rows = every category booked in the months (most booked first), columns = the months (oldest first).
    public static ReportMatrix CategoryByMonth(IEnumerable<ReportLineRow> lines, IReadOnlyList<DateOnly> months)
    {
        var inRange = lines.Where(l => months.Any(m => SameMonth(l.Date, m))).ToList();
        var rows = inRange.GroupBy(l => l.Category)
            .Select(g => new ReportMatrixRow(g.Key, null, months.Select(m => CellOf(g.Where(l => SameMonth(l.Date, m)))).ToList()))
            .OrderByDescending(r => r.Total.Count).ThenByDescending(r => r.Total.Revenue).ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ReportMatrix
        {
            Title = "Category × Month",
            Subtitle = $"Last 6 months ({MonthText(months[0])} – {MonthText(months[^1])}). Each cell: times booked (every status) and the paid revenue of those services.",
            RowHeader = "Category",
            CountWord = "times booked",
            Columns = months.Select(MonthText).ToList(),
            Rows = rows
        };
    }

    /// Rows = every category booked in the month, columns = the six booking statuses.
    public static ReportMatrix CategoryByStatus(IEnumerable<ReportLineRow> monthLines, string monthLabel)
    {
        var rows = monthLines.GroupBy(l => l.Category)
            .Select(g => new ReportMatrixRow(g.Key, null, StatusOrder.Select(s => CellOf(g.Where(l => l.Status == s))).ToList()))
            .OrderByDescending(r => r.Total.Count).ThenByDescending(r => r.Total.Revenue).ThenBy(r => r.Label, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return new ReportMatrix
        {
            Title = "Category × Status",
            Subtitle = $"{monthLabel}. Each cell: times booked and the paid revenue of those services, by the booking's status.",
            RowHeader = "Category",
            CountWord = "times booked",
            Columns = StatusOrder,
            Rows = rows
        };
    }

    /// Rows = Monday to Sunday (always all seven), columns = the four time slots of the service's start time.
    public static ReportMatrix DayByTime(IEnumerable<ReportBookingRow> monthBookings, string monthLabel)
    {
        var list = monthBookings.ToList();
        var rows = Days.Select(d => new ReportMatrixRow(
                CultureInfo.InvariantCulture.DateTimeFormat.GetDayName(d), null,
                Enumerable.Range(0, SlotNames.Count).Select(s => CellOf(list.Where(b => b.Date.DayOfWeek == d && Slot(b.Time) == s))).ToList()))
            .ToList();
        return new ReportMatrix
        {
            Title = "Day × Time (busy hours)",
            Subtitle = $"{monthLabel}, by the day and start time of the service (Cebu time). Each cell: bookings (every status) and paid revenue.",
            RowHeader = "Day",
            Columns = SlotNames,
            ColumnSubs = SlotTimes,
            Rows = rows
        };
    }

    /// Rows = the busiest providers over the months (most bookings, then most revenue, then name), then one row for all the
    /// others so the totals stay complete; columns = the months.
    public static ReportMatrix ProviderByMonth(IEnumerable<ReportBookingRow> bookings, IReadOnlyList<DateOnly> months, int top = 10)
    {
        var inRange = bookings.Where(b => months.Any(m => SameMonth(b.Date, m))).ToList();
        ReportMatrixRow RowOf(string label, string? sub, IEnumerable<ReportBookingRow> rows)
        {
            var list = rows.ToList();
            return new ReportMatrixRow(label, sub, months.Select(m => CellOf(list.Where(b => SameMonth(b.Date, m)))).ToList());
        }

        var ranked = inRange.GroupBy(b => b.ProviderId)
            .Select(g => new { Rows = g.ToList(), First = g.First(), Count = g.Count(), Revenue = g.Where(b => b.IsPaid).Sum(b => b.TotalFee) })
            .OrderByDescending(p => p.Count).ThenByDescending(p => p.Revenue).ThenBy(p => p.First.ProviderName, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var rows = ranked.Take(top).Select(p => RowOf(p.First.ProviderName, p.First.Business, p.Rows)).ToList();
        var others = ranked.Skip(top).ToList();
        if (others.Count > 0)
            rows.Add(RowOf("Other providers", $"{others.Count} more provider{(others.Count == 1 ? "" : "s")}", others.SelectMany(p => p.Rows)));

        return new ReportMatrix
        {
            Title = "Provider × Month",
            Subtitle = $"Last 6 months ({MonthText(months[0])} – {MonthText(months[^1])}): the {top} busiest providers. Each cell: bookings (every status) and paid revenue.",
            RowHeader = "Provider",
            Columns = months.Select(MonthText).ToList(),
            Rows = rows
        };
    }

    /// The month's busiest providers: most bookings (every status), then most paid revenue, then name.
    public static IReadOnlyList<ReportTopProvider> TopProviders(IEnumerable<ReportBookingRow> monthBookings, int top = 5) =>
        monthBookings.GroupBy(b => b.ProviderId)
            .Select(g => new
            {
                First = g.First(),
                Count = g.Count(),
                Completed = g.Count(b => b.Status == BookingStatuses.Completed),
                Revenue = g.Where(b => b.IsPaid).Sum(b => b.TotalFee)
            })
            .OrderByDescending(p => p.Count).ThenByDescending(p => p.Revenue).ThenBy(p => p.First.ProviderName, StringComparer.OrdinalIgnoreCase)
            .Take(top)
            .Select((p, i) => new ReportTopProvider(i + 1, p.First.ProviderName, p.First.Business, p.Count, p.Completed, p.Revenue,
                p.First.AvgRating, p.First.ReviewCount))
            .ToList();

    private static bool SameMonth(DateOnly d, DateOnly month) => d.Year == month.Year && d.Month == month.Month;
}
