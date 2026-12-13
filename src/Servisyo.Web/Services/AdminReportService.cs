using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Models;
using Servisyo.Web.ViewModels;

namespace Servisyo.Web.Services;

public record AdminReportResult(bool Allowed, AdminReportViewModel? Report);

public interface IAdminReportService
{
    /// The monthly report for one month ("2026-10"; empty = this month, Cebu time) and one type ("dashboard" - the
    /// default -, "summary", "details" or "all" = the three together). Active administrators only.
    Task<AdminReportResult> GetMonthlyAsync(int adminUserId, string? month, string? type = null, CancellationToken ct = default);
}

/// How the numbers are worked out (stated on the report too):
///  - a booking belongs to the month of its BOOKING DATE (the day of the service);
///  - revenue = total fee of the PAID bookings of that month ("Approve & Pay");
///  - platform fee = a percentage of revenue, from the setting Reports:PlatformFeePercent (default 10). SERVISYO stores no
///    commission yet, so this is an ESTIMATE; provider earnings = revenue - platform fee;
///  - "in demand" = how many times a category's services were booked in the month (every status);
///  - Details (database v2.15 request): every booking of the month with its payment, and the 10% (setting) platform fee of
///    a PAID booking; every account registered in the month, in Cebu time. Nothing is stored: all of it is worked out here.
public class AdminReportService : IAdminReportService
{
    public const decimal DefaultPlatformFeePercent = 10m;

    /// The Month list goes back at least to January 2026 (further when there are older records).
    public static readonly DateOnly FirstReportMonth = new(2026, 1, 1);
    private static readonly TimeSpan Manila = TimeSpan.FromHours(8);
    private static readonly CultureInfo En = CultureInfo.InvariantCulture;

    private readonly ServisyoDbContext _db;
    private readonly TimeProvider _clock;
    private readonly decimal _feePercent;

    public AdminReportService(ServisyoDbContext db, IConfiguration? config = null, TimeProvider? clock = null)
    {
        _db = db;
        _clock = clock ?? TimeProvider.System;
        var configured = config?["Reports:PlatformFeePercent"];
        _feePercent = decimal.TryParse(configured, NumberStyles.Number, En, out var p) && p is >= 0 and <= 100 ? p : DefaultPlatformFeePercent;
    }

    public async Task<AdminReportResult> GetMonthlyAsync(int adminUserId, string? month, string? type = null, CancellationToken ct = default)
    {
        var admin = await _db.Users.AsNoTracking()
            .Where(u => u.UserId == adminUserId && u.Role == Roles.Administrator && u.AccountStatus == AccountStatuses.Active)
            .Select(u => new { u.FirstName, u.LastName })
            .FirstOrDefaultAsync(ct);
        if (admin is null) return new(false, null);

        var nowCebu = _clock.GetUtcNow().ToOffset(Manila);
        var thisMonth = new DateOnly(nowCebu.Year, nowCebu.Month, 1);
        var first = DateTime.TryParseExact(month, "yyyy-MM", En, DateTimeStyles.None, out var picked)
            ? new DateOnly(picked.Year, picked.Month, 1)
            : thisMonth;
        var reportType = ReportTypes.Parse(type);
        var next = first.AddMonths(1);

        var inMonth = _db.Bookings.AsNoTracking().Where(b => b.BookingDate >= first && b.BookingDate < next);

        // ---- sales
        var paid = inMonth.Where(b => b.PaymentStatus == PaymentStatuses.Paid);
        var revenue = await paid.SumAsync(b => (decimal?)b.TotalFee, ct) ?? 0m;
        var paidCount = await paid.CountAsync(ct);
        var fees = Math.Round(revenue * _feePercent / 100m, 2, MidpointRounding.AwayFromZero);

        // ---- bookings by status
        var statusRows = await inMonth.GroupBy(b => b.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);
        int CountOf(string s) => statusRows.Where(r => r.Status == s).Sum(r => r.Count);
        var completed = CountOf(BookingStatuses.Completed);
        var cancelled = CountOf(BookingStatuses.Cancelled);
        var rejected = CountOf(BookingStatuses.Rejected);
        var finished = completed + cancelled + rejected;
        var order = new[] { BookingStatuses.Pending, BookingStatuses.Accepted, BookingStatuses.InProgress, BookingStatuses.Completed, BookingStatuses.Cancelled, BookingStatuses.Rejected };

        // ---- top 5 categories
        var categoryRows = await _db.BookingServices.AsNoTracking()
            .Where(bs => bs.Booking.BookingDate >= first && bs.Booking.BookingDate < next)
            .GroupBy(bs => bs.Service.Category.CategoryName)
            .Select(g => new { Name = g.Key, Count = g.Count() })
            .ToListAsync(ct);
        var allBooked = categoryRows.Sum(c => c.Count);
        var top = categoryRows.OrderByDescending(c => c.Count).ThenBy(c => c.Name).Take(5)
            .Select((c, i) => new ReportCategory(i + 1, c.Name, c.Count, allBooked == 0 ? 0 : Math.Round(c.Count * 100m / allBooked, 1)))
            .ToList();

        // ---- people
        var monthStartUtc = first.ToDateTime(TimeOnly.MinValue) - Manila;
        var monthEndUtc = next.ToDateTime(TimeOnly.MinValue) - Manila;

        var activeCustomers = await _db.Customers.CountAsync(c => c.User.AccountStatus == AccountStatuses.Active, ct);
        var activeProviders = await _db.Providers.CountAsync(p => p.ApprovalStatus == ApprovalStatuses.Approved && p.User.AccountStatus == AccountStatuses.Active, ct);
        var pending = await _db.Providers.CountAsync(p => p.ApprovalStatus == ApprovalStatuses.Pending, ct);
        var newCustomers = await _db.Users.CountAsync(u => u.Role == Roles.Customer && u.CreatedAt >= monthStartUtc && u.CreatedAt < monthEndUtc, ct);
        var newProviders = await _db.Users.CountAsync(u => u.Role == Roles.ServiceProvider && u.CreatedAt >= monthStartUtc && u.CreatedAt < monthEndUtc, ct);
        var newAdmins = await _db.Users.CountAsync(u => u.Role == Roles.Administrator && u.CreatedAt >= monthStartUtc && u.CreatedAt < monthEndUtc, ct);

        // ---- last 6 months (oldest first, ending with the chosen month)
        var trend = new List<ReportMonthRevenue>();
        for (var i = 5; i >= 0; i--)
        {
            var m = first.AddMonths(-i);
            var mNext = m.AddMonths(1);
            var q = _db.Bookings.AsNoTracking().Where(b => b.BookingDate >= m && b.BookingDate < mNext && b.PaymentStatus == PaymentStatuses.Paid);
            trend.Add(new ReportMonthRevenue(m.ToString("MMM yyyy", En), await q.SumAsync(b => (decimal?)b.TotalFee, ct) ?? 0m, await q.CountAsync(ct)));
        }

        var vm = new AdminReportViewModel
        {
            Type = reportType,
            MonthOptions = await MonthOptionsAsync(thisMonth, first, ct),
            MonthKey = first.ToString("yyyy-MM", En),
            MonthLabel = first.ToString("MMMM yyyy", En),
            GeneratedText = nowCebu.ToString("MMM d, yyyy h:mm tt", En) + " (Cebu time)",
            GeneratedBy = $"{admin.FirstName} {admin.LastName}".Trim(),
            TotalRevenue = revenue,
            PlatformFeePercent = _feePercent,
            PlatformFees = fees,
            ProviderEarnings = revenue - fees,
            PaidBookings = paidCount,
            AverageBookingValue = paidCount == 0 ? 0 : Math.Round(revenue / paidCount, 2),
            TotalBookings = statusRows.Sum(r => r.Count),
            Completed = completed,
            Cancelled = cancelled,
            Rejected = rejected,
            CompletionRatePercent = finished == 0 ? 0 : Math.Round(completed * 100m / finished, 1),
            ByStatus = order.Select(s => new ReportStatusCount(s, CountOf(s))).ToList(),
            TopCategories = top,
            ActiveCustomers = activeCustomers,
            ActiveProviders = activeProviders,
            PendingApplications = pending,
            NewCustomers = newCustomers,
            NewProviders = newProviders,
            NewAdmins = newAdmins,
            Trend = trend
        };

        if (ReportTypes.ShowsDetails(reportType))          // Details, and All (v2.16)
        {
            vm.BookingLines = await BookingLinesAsync(first, next, ct);
            vm.Registrations = await RegistrationsAsync(monthStartUtc, monthEndUtc, ct);
        }
        return new(true, vm);
    }

    // ------------------------------------------------------------------ the Month list

    /// Newest first: from the later of this month and the last booked month, down to the earlier of the first record
    /// (an account or a booking) and January 2026. The chosen month is always in the list.
    private async Task<IReadOnlyList<ReportMonthOption>> MonthOptionsAsync(DateOnly thisMonth, DateOnly chosen, CancellationToken ct)
    {
        var firstBooking = await _db.Bookings.AsNoTracking().MinAsync(b => (DateOnly?)b.BookingDate, ct);
        var lastBooking = await _db.Bookings.AsNoTracking().MaxAsync(b => (DateOnly?)b.BookingDate, ct);
        var firstAccount = await _db.Users.AsNoTracking().MinAsync(u => (DateTime?)u.CreatedAt, ct);

        static DateOnly MonthOf(DateOnly d) => new(d.Year, d.Month, 1);
        var oldest = FirstReportMonth;
        if (firstBooking is DateOnly fb && MonthOf(fb) < oldest) oldest = MonthOf(fb);
        if (firstAccount is DateTime fa)
        {
            var cebu = new DateTimeOffset(DateTime.SpecifyKind(fa, DateTimeKind.Utc)).ToOffset(Manila);
            var m = new DateOnly(cebu.Year, cebu.Month, 1);
            if (m < oldest) oldest = m;
        }
        var newest = thisMonth;
        if (lastBooking is DateOnly lb && MonthOf(lb) > newest) newest = MonthOf(lb);
        if (chosen > newest) newest = chosen;
        if (chosen < oldest) oldest = chosen;

        var list = new List<ReportMonthOption>();
        for (var m = newest; m >= oldest && list.Count < 240; m = m.AddMonths(-1))       // at most 20 years
            list.Add(new ReportMonthOption(m.ToString("yyyy-MM", En), m.ToString("MMMM yyyy", En)));
        return list;
    }

    // ------------------------------------------------------------------ Details

    private async Task<IReadOnlyList<ReportBookingLine>> BookingLinesAsync(DateOnly first, DateOnly next, CancellationToken ct)
    {
        var rows = await _db.Bookings.AsNoTracking()
            .Where(b => b.BookingDate >= first && b.BookingDate < next)
            .OrderBy(b => b.BookingDate).ThenBy(b => b.BookingTime).ThenBy(b => b.BookingId)
            .Select(b => new
            {
                b.BookingId, b.BookingDate, b.BookingTime, b.TotalFee, b.Status, b.PaymentStatus,
                CustomerFirst = b.Customer.User.FirstName, CustomerLast = b.Customer.User.LastName,
                ProviderFirst = b.Provider.User.FirstName, ProviderLast = b.Provider.User.LastName, b.Provider.BusinessName,
                Services = b.Services.OrderBy(s => s.BookingServiceId).Select(s => new { s.Service.ServiceName, s.Service.Category.CategoryName }).ToList(),
                Method = b.PaymentDetail != null ? b.PaymentDetail.Payment.MethodName : null,
                Reference = b.PaymentDetail != null ? b.PaymentDetail.TransactionReference : null,
                PaymentRecord = b.PaymentDetail != null ? b.PaymentDetail.PaymentStatus : null
            })
            .ToListAsync(ct);

        return rows.Select(r =>
        {
            var paid = r.PaymentStatus == PaymentStatuses.Paid;
            var fee = paid ? Math.Round(r.TotalFee * _feePercent / 100m, 2, MidpointRounding.AwayFromZero) : (decimal?)null;
            var when = r.BookingDate.ToDateTime(r.BookingTime).ToString("MMM d, yyyy h:mm tt", En);
            var payment = r.Method is null
                ? "Not paid yet"
                : $"{r.Method} · {r.Reference}" + (r.PaymentRecord is null ? "" : $" ({PaymentWord(r.PaymentRecord)})");
            return new ReportBookingLine(
                r.BookingId, when,
                $"{r.CustomerFirst} {r.CustomerLast}".Trim(),
                string.Join(", ", r.Services.Select(s => s.ServiceName).Distinct()),
                string.Join(", ", r.Services.Select(s => s.CategoryName).Distinct()),
                $"{r.ProviderFirst} {r.ProviderLast}".Trim() + (string.IsNullOrWhiteSpace(r.BusinessName) ? "" : $" ({r.BusinessName})"),
                payment, r.TotalFee, fee, r.Status, paid);
        }).ToList();
    }

    /// "PendingCollection" -> "to collect"; the others as they are, in lower case.
    private static string PaymentWord(string status) =>
        status == PaymentRecordStatuses.PendingCollection ? "to collect" : status.ToLowerInvariant();

    private async Task<IReadOnlyList<ReportRegistrationLine>> RegistrationsAsync(DateTime startUtc, DateTime endUtc, CancellationToken ct)
    {
        var rows = await _db.Users.AsNoTracking()
            .Where(u => u.CreatedAt >= startUtc && u.CreatedAt < endUtc)
            .OrderBy(u => u.CreatedAt).ThenBy(u => u.UserId)
            .Select(u => new { u.FirstName, u.MiddleName, u.LastName, u.Role, u.Email, u.CreatedAt, u.AccountStatus })
            .ToListAsync(ct);

        return rows.Select(u => new ReportRegistrationLine(
            string.Join(" ", new[] { u.FirstName, u.MiddleName, u.LastName }.Where(x => !string.IsNullOrWhiteSpace(x))),
            u.Role == Roles.Administrator ? "Admin" : u.Role,
            u.Email,
            new DateTimeOffset(DateTime.SpecifyKind(u.CreatedAt, DateTimeKind.Utc)).ToOffset(Manila).ToString("MMM d, yyyy h:mm tt", En),
            u.AccountStatus)).ToList();
    }
}
