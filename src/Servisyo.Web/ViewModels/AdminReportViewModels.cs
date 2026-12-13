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

/// The reports (database v2.15 request): Dashboard (visuals), Summary (totals), Details (every line); v2.16: All = the
/// three together in one document (Dashboard, then Summary, then Details).
public enum ReportType { Dashboard, Summary, Details, All }

public static class ReportTypes
{
    /// "summary" / "Details" / " DETAILS " -> the type; anything else (or nothing) -> Dashboard.
    public static ReportType Parse(string? type) => type?.Trim().ToLowerInvariant() switch
    {
        "summary" => ReportType.Summary,
        "details" => ReportType.Details,
        "all" => ReportType.All,
        _ => ReportType.Dashboard
    };

    /// The value in the address: "dashboard", "summary", "details", "all".
    public static string Key(ReportType type) => type.ToString().ToLowerInvariant();

    /// The text in the Report list.
    public static string Label(ReportType type) => type == ReportType.All ? "All (Dashboard + Summary + Details)" : type.ToString();

    /// The type's word in the printed header: "Monthly Combined Report · ..." for All.
    public static string HeadingWord(ReportType type) => type == ReportType.All ? "Combined" : type.ToString();

    public static readonly IReadOnlyList<ReportType> All = new[] { ReportType.Dashboard, ReportType.Summary, ReportType.Details, ReportType.All };

    /// Which parts a report shows (All shows the three).
    public static bool ShowsDashboard(ReportType type) => type is ReportType.Dashboard or ReportType.All;
    public static bool ShowsSummary(ReportType type) => type is ReportType.Summary or ReportType.All;
    public static bool ShowsDetails(ReportType type) => type is ReportType.Details or ReportType.All;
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

    // Details and All only (empty for Dashboard and Summary)
    public IReadOnlyList<ReportBookingLine> BookingLines { get; set; } = Array.Empty<ReportBookingLine>();
    public IReadOnlyList<ReportRegistrationLine> Registrations { get; set; } = Array.Empty<ReportRegistrationLine>();
    public decimal DetailsAmountTotal => BookingLines.Sum(b => b.Amount);
    public decimal DetailsPaidTotal => BookingLines.Where(b => b.IsPaid).Sum(b => b.Amount);
    public decimal DetailsFeeTotal => BookingLines.Sum(b => b.PlatformFee ?? 0m);
}
