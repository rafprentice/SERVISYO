using System.Globalization;

namespace Servisyo.Web.ViewModels;

public record ReportStatusCount(string Status, int Count);
public record ReportCategory(int Rank, string Name, int Bookings, decimal SharePercent);
public record ReportMonthRevenue(string Month, decimal Revenue, int PaidBookings);

/// One entry of the Month list: "2026-12" / "December 2026".
public record ReportMonthOption(string Key, string Label);

/// One booking of the Details report. PlatformFee is null until the booking is paid.
public record ReportBookingLine(
    int BookingId, string WhenText, string CustomerName, string Services, string Categories, string ProviderName,
    string PaymentText, decimal Amount, decimal? PlatformFee, string Status, bool IsPaid);

/// One account registered in the month (Details report). Role "Admin" for an administrator.
public record ReportRegistrationLine(string Name, string Role, string Email, string RegisteredText, string Status);

/// Dashboard (v2.16 report enhancements): one of the month's busiest providers. Rating = the provider's overall rating.
public record ReportTopProvider(int Rank, string Name, string? Business, int Bookings, int Completed, decimal PaidRevenue,
    decimal? AvgRating, int ReviewCount);

/// The month's headline figures; the report keeps last month's too, for "vs last month".
public record ReportPeriodFigures(decimal Revenue, decimal PlatformFees, decimal ProviderEarnings, int PaidBookings,
    decimal AverageBookingValue, int TotalBookings, decimal CompletionRatePercent, decimal CancellationRatePercent, int NewCustomers)
{
    public static readonly ReportPeriodFigures Zero = new(0, 0, 0, 0, 0, 0, 0, 0, 0);
}

public enum ReportTone { Neutral, Good, Bad }

/// "▲ 12.5% vs Nov" under a card. Tone says whether the change is good news (green) or bad news (red); the arrow and the
/// words always say it too, so it is never colour alone.
public record ReportChange(string Text, ReportTone Tone);

public static class ReportChanges
{
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    /// Amounts and counts: the change in per cent of last month. Rates (points = true): the change in percentage points.
    /// upIsGood = false for a figure that should go down (the cancellation rate).
    public static ReportChange Of(decimal current, decimal previous, string previousMonth, bool upIsGood = true, bool points = false)
    {
        if (current == previous)
            return new($"= same as {previousMonth}", ReportTone.Neutral);

        var up = current > previous;
        var tone = up == upIsGood ? ReportTone.Good : ReportTone.Bad;
        var arrow = up ? "▲" : "▼";
        if (points)
            return new($"{arrow} {Math.Abs(current - previous).ToString("0.0", En)} pts vs {previousMonth}", tone);
        if (previous == 0)
            return new($"{arrow} new (0 in {previousMonth})", tone);

        var pct = Math.Abs(current - previous) * 100m / previous;
        var text = pct < 0.1m ? "<0.1" : Math.Round(pct, 1, MidpointRounding.AwayFromZero).ToString("#,##0.0", En);
        return new($"{arrow} {text}% vs {previousMonth}", tone);
    }
}

/// One cell of a matrix report: how many (bookings, or times a service was booked) and the paid revenue of them.
public record ReportMatrixCell(int Count, decimal Revenue)
{
    public static readonly ReportMatrixCell Empty = new(0, 0m);
    public static ReportMatrixCell Sum(IEnumerable<ReportMatrixCell> cells)
    {
        int count = 0; decimal revenue = 0m;
        foreach (var c in cells) { count += c.Count; revenue += c.Revenue; }
        return new(count, revenue);
    }
}

public record ReportMatrixRow(string Label, string? Sub, IReadOnlyList<ReportMatrixCell> Cells)
{
    public ReportMatrixCell Total => ReportMatrixCell.Sum(Cells);
}

/// A cross-table (v2.16 report enhancements): rows x columns, each cell a count and the paid revenue, with a total for every
/// row and every column. The cells are shaded by their count (0 = no shade, 1-4 = light to dark, against the biggest cell).
public class ReportMatrix
{
    public string Title { get; init; } = string.Empty;
    public string Subtitle { get; init; } = string.Empty;
    public string RowHeader { get; init; } = string.Empty;
    public string CountWord { get; init; } = "bookings";                 // "bookings" or "times booked"
    public IReadOnlyList<string> Columns { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string?> ColumnSubs { get; init; } = Array.Empty<string?>();
    public IReadOnlyList<ReportMatrixRow> Rows { get; init; } = Array.Empty<ReportMatrixRow>();

    public IReadOnlyList<ReportMatrixCell> ColumnTotals =>
        Enumerable.Range(0, Columns.Count).Select(i => ReportMatrixCell.Sum(Rows.Select(r => r.Cells[i]))).ToList();
    public ReportMatrixCell GrandTotal => ReportMatrixCell.Sum(Rows.Select(r => r.Total));
    public int MaxCount => Rows.SelectMany(r => r.Cells).Select(c => c.Count).DefaultIfEmpty(0).Max();

    /// 0 for an empty cell; otherwise 1 (light) to 4 (dark), by the cell's share of the biggest cell.
    public int Shade(ReportMatrixCell cell) =>
        cell.Count <= 0 || MaxCount <= 0 ? 0 : (int)Math.Ceiling(4m * cell.Count / MaxCount);
}

/// The reports (database v2.15 request): Dashboard (visuals), Summary (totals), Details (every line); v2.16: All = every
/// part in one document; v2.16 report enhancements: Matrix (cross-tables), which All prints last.
public enum ReportType { Dashboard, Summary, Details, Matrix, All }

public static class ReportTypes
{
    /// "summary" / "Details" / " DETAILS " -> the type; anything else (or nothing) -> Dashboard.
    public static ReportType Parse(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "summary" => ReportType.Summary,
        "details" => ReportType.Details,
        "matrix" => ReportType.Matrix,
        "all" => ReportType.All,
        _ => ReportType.Dashboard
    };

    /// The value in the address: "dashboard", "summary", "details", "matrix", "all".
    public static string Key(ReportType type) => type.ToString().ToLowerInvariant();

    /// The text in the Report list.
    public static string Label(ReportType type) => type == ReportType.All ? "All (Dashboard + Summary + Details + Matrix)" : type.ToString();

    /// The type's word in the printed header: "Monthly Combined Report · ..." for All.
    public static string HeadingWord(ReportType type) => type == ReportType.All ? "Combined" : type.ToString();

    public static readonly IReadOnlyList<ReportType> All =
        new[] { ReportType.Dashboard, ReportType.Summary, ReportType.Details, ReportType.Matrix, ReportType.All };

    /// Which parts a report shows (All shows every part).
    public static bool ShowsDashboard(ReportType type) => type is ReportType.Dashboard or ReportType.All;
    public static bool ShowsSummary(ReportType type) => type is ReportType.Summary or ReportType.All;
    public static bool ShowsDetails(ReportType type) => type is ReportType.Details or ReportType.All;
    public static bool ShowsMatrix(ReportType type) => type is ReportType.Matrix or ReportType.All;
}

/// The monthly report that the admin prints / saves as PDF.
public class AdminReportViewModel
{
    public ReportType Type { get; set; } = ReportType.Dashboard;
    public string TypeKey => ReportTypes.Key(Type);              // "dashboard" (for the Report list)
    public string TypeLabel => ReportTypes.HeadingWord(Type);    // "Dashboard" ... "Combined" (All)

    public string MonthKey { get; set; } = string.Empty;         // "2026-10" (for the Month list)
    public string MonthLabel { get; set; } = string.Empty;       // "October 2026"
    public string GeneratedText { get; set; } = string.Empty;    // "Oct 28, 2026 10:15 PM (Cebu time)"
    public string GeneratedBy { get; set; } = string.Empty;

    /// The printed header: "Monthly Summary Report · December 2026".
    public string Heading => $"Monthly {TypeLabel} Report · {MonthLabel}";

    /// Newest first, from this month down to January 2026 (or the first record).
    public IReadOnlyList<ReportMonthOption> MonthOptions { get; set; } = Array.Empty<ReportMonthOption>();

    // sales
    public decimal TotalRevenue { get; set; }
    public decimal PlatformFeePercent { get; set; }
    public decimal PlatformFees { get; set; }
    public decimal ProviderEarnings { get; set; }
    public int PaidBookings { get; set; }
    public decimal AverageBookingValue { get; set; }
    public string FeeLabel => $"Platform Fee ({PlatformFeePercent.ToString("0.##", CultureInfo.InvariantCulture)}%)";

    // bookings
    public int TotalBookings { get; set; }
    public int Completed { get; set; }
    public int Cancelled { get; set; }
    public int Rejected { get; set; }
    public decimal CompletionRatePercent { get; set; }          // completed / (completed + cancelled + rejected)
    public decimal CancellationRatePercent { get; set; }        // cancelled / (completed + cancelled + rejected)
    public IReadOnlyList<ReportStatusCount> ByStatus { get; set; } = Array.Empty<ReportStatusCount>();

    // demand
    public IReadOnlyList<ReportCategory> TopCategories { get; set; } = Array.Empty<ReportCategory>();

    // people
    public int ActiveCustomers { get; set; }
    public int ActiveProviders { get; set; }
    public int PendingApplications { get; set; }
    public int NewCustomers { get; set; }
    public int NewProviders { get; set; }
    public int NewAdmins { get; set; }

    public IReadOnlyList<ReportMonthRevenue> Trend { get; set; } = Array.Empty<ReportMonthRevenue>();   // last 6 months

    // ---- v2.16 report enhancements: last month, the busiest providers, the matrices
    public string PreviousMonthShort { get; set; } = string.Empty;     // "Nov"
    public string PreviousMonthLabel { get; set; } = string.Empty;     // "November 2026"
    public ReportPeriodFigures Previous { get; set; } = ReportPeriodFigures.Zero;
    public IReadOnlyList<ReportTopProvider> TopProviders { get; set; } = Array.Empty<ReportTopProvider>();

    public ReportChange RevenueChange => ReportChanges.Of(TotalRevenue, Previous.Revenue, PreviousMonthShort);
    public ReportChange PlatformFeesChange => ReportChanges.Of(PlatformFees, Previous.PlatformFees, PreviousMonthShort);
    public ReportChange ProviderEarningsChange => ReportChanges.Of(ProviderEarnings, Previous.ProviderEarnings, PreviousMonthShort);
    public ReportChange PaidBookingsChange => ReportChanges.Of(PaidBookings, Previous.PaidBookings, PreviousMonthShort);
    public ReportChange TotalBookingsChange => ReportChanges.Of(TotalBookings, Previous.TotalBookings, PreviousMonthShort);
    public ReportChange CompletionRateChange => ReportChanges.Of(CompletionRatePercent, Previous.CompletionRatePercent, PreviousMonthShort, points: true);
    public ReportChange CancellationRateChange => ReportChanges.Of(CancellationRatePercent, Previous.CancellationRatePercent, PreviousMonthShort, upIsGood: false, points: true);
    public ReportChange NewCustomersChange => ReportChanges.Of(NewCustomers, Previous.NewCustomers, PreviousMonthShort);

    /// Matrix and All only (empty otherwise): Category x Month, Category x Status, Day x Time, Provider x Month.
    public IReadOnlyList<ReportMatrix> Matrices { get; set; } = Array.Empty<ReportMatrix>();

    // Details and All only (empty for Dashboard and Summary)
    public IReadOnlyList<ReportBookingLine> BookingLines { get; set; } = Array.Empty<ReportBookingLine>();
    public IReadOnlyList<ReportRegistrationLine> Registrations { get; set; } = Array.Empty<ReportRegistrationLine>();
    public decimal DetailsAmountTotal => BookingLines.Sum(b => b.Amount);
    public decimal DetailsPaidTotal => BookingLines.Where(b => b.IsPaid).Sum(b => b.Amount);
    public decimal DetailsFeeTotal => BookingLines.Sum(b => b.PlatformFee ?? 0m);
}
