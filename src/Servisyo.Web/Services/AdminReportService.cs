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
    /// default -, "summary", "details", "matrix" or "all" = every part together). Active administrators only.
    Task<AdminReportResult> GetMonthlyAsync(int adminUserId, string? month, string? type = null, CancellationToken ct = default);
}

/// How the numbers are worked out (stated on the report too):
///  - a booking belongs to the month of its BOOKING DATE (the day of the service);
///  - revenue = total fee of the PAID bookings of that month ("Approve & Pay");
///  - platform fee = a percentage of revenue, from the setting Reports:PlatformFeePercent (default 10). SERVISYO stores no
///    commission yet, so this is an ESTIMATE; provider earnings = revenue - platform fee;
///  - "in demand" = how many times a category's services were booked in the month (every status);
///  - Details (database v2.15 request): every booking of the month with its payment, and the 10% (setting) platform fee of
///    a PAID booking; every account registered in the month, in Cebu time;
///  - v2.16 report enhancements: last month's figures for "vs last month", the month's busiest providers, and the Matrix
///    report (ReportMatrices). Nothing is stored: all of it is worked out here.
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

        // ---- the month, and the month before it (v2.16 report enhancements: "vs last month" on the Dashboard cards)
        var current = await PeriodAsync(first, next, ct);
        var previousFirst = first.AddMonths(-1);
        var figures = Figures(current);
        var previousFigures = Figures(await PeriodAsync(previousFirst, first, ct));

        // ---- bookings by status
        int CountOf(string s) => current.ByStatus.GetValueOrDefault(s);
        var order = ReportMatrices.StatusOrder;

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
            TotalRevenue = figures.Revenue,
            PlatformFeePercent = _feePercent,
            PlatformFees = figures.PlatformFees,
            ProviderEarnings = figures.ProviderEarnings,
            PaidBookings = figures.PaidBookings,
            AverageBookingValue = figures.AverageBookingValue,
            TotalBookings = figures.TotalBookings,
            Completed = CountOf(BookingStatuses.Completed),
            Cancelled = CountOf(BookingStatuses.Cancelled),
            Rejected = CountOf(BookingStatuses.Rejected),
            CompletionRatePercent = figures.CompletionRatePercent,
            CancellationRatePercent = figures.CancellationRatePercent,
            ByStatus = order.Select(s => new ReportStatusCount(s, CountOf(s))).ToList(),
            TopCategories = top,
            ActiveCustomers = activeCustomers,
            ActiveProviders = activeProviders,
            PendingApplications = pending,
            NewCustomers = current.NewCustomers,
            NewProviders = current.NewProviders,
            NewAdmins = current.NewAdmins,
            Trend = trend,
            PreviousMonthShort = previousFirst.ToString("MMM", En),
            PreviousMonthLabel = previousFirst.ToString("MMMM yyyy", En),
            Previous = previousFigures
        };

        // ---- v2.16 report enhancements: the month's busiest providers, and (Matrix, All) the four matrices
        var months = Enumerable.Range(0, 6).Select(i => first.AddMonths(i - 5)).ToList();
        var bookingRows = await BookingRowsAsync(months[0], next, ct);
        var monthRows = bookingRows.Where(b => b.Date >= first).ToList();
        vm.TopProviders = ReportMatrices.TopProviders(monthRows);
        if (ReportTypes.ShowsMatrix(reportType))
        {
            var lines = await LineRowsAsync(months[0], next, ct);
            vm.Matrices = new[]
            {
                ReportMatrices.CategoryByMonth(lines, months),
                ReportMatrices.CategoryByStatus(lines.Where(l => l.Date >= first), vm.MonthLabel),
                ReportMatrices.DayByTime(monthRows, vm.MonthLabel),
                ReportMatrices.ProviderByMonth(bookingRows, months)
            };
        }

        if (ReportTypes.ShowsDetails(reportType))          // Details, and All (v2.16)
        {
            vm.BookingLines = await BookingLinesAsync(first, next, ct);
            vm.Registrations = await RegistrationsAsync(monthStartUtc, monthEndUtc, ct);
        }
        return new(true, vm);
    }

    // ------------------------------------------------------------------ one month's headline figures

    /// The counts of one month (Cebu calendar): revenue and number of PAID bookings, bookings per status, new accounts.
    private sealed record PeriodCounts(decimal Revenue, int PaidBookings, IReadOnlyDictionary<string, int> ByStatus,
        int NewCustomers, int NewProviders, int NewAdmins);

    private async Task<PeriodCounts> PeriodAsync(DateOnly first, DateOnly next, CancellationToken ct)
    {
        var inMonth = _db.Bookings.AsNoTracking().Where(b => b.BookingDate >= first && b.BookingDate < next);
        var paid = inMonth.Where(b => b.PaymentStatus == PaymentStatuses.Paid);
        var revenue = await paid.SumAsync(b => (decimal?)b.TotalFee, ct) ?? 0m;
        var paidCount = await paid.CountAsync(ct);
        var statusRows = await inMonth.GroupBy(b => b.Status).Select(g => new { Status = g.Key, Count = g.Count() }).ToListAsync(ct);

        var startUtc = first.ToDateTime(TimeOnly.MinValue) - Manila;     // the Cebu month in UTC (CREATED_AT is UTC)
        var endUtc = next.ToDateTime(TimeOnly.MinValue) - Manila;
        var joined = _db.Users.AsNoTracking().Where(u => u.CreatedAt >= startUtc && u.CreatedAt < endUtc);
        return new PeriodCounts(revenue, paidCount,
            statusRows.GroupBy(r => r.Status).ToDictionary(g => g.Key, g => g.Sum(r => r.Count)),
            await joined.CountAsync(u => u.Role == Roles.Customer, ct),
            await joined.CountAsync(u => u.Role == Roles.ServiceProvider, ct),
            await joined.CountAsync(u => u.Role == Roles.Administrator, ct));
    }

    /// Fees, earnings, average and rates from the counts. Completion and cancellation rates share one base: the finished
    /// bookings (completed, cancelled or rejected), so completion + cancellation + rejection = 100%.
    private ReportPeriodFigures Figures(PeriodCounts c)
    {
        var fees = Math.Round(c.Revenue * _feePercent / 100m, 2, MidpointRounding.AwayFromZero);
        int Of(string s) => c.ByStatus.GetValueOrDefault(s);
        var completed = Of(BookingStatuses.Completed);
        var cancelled = Of(BookingStatuses.Cancelled);
        var finished = completed + cancelled + Of(BookingStatuses.Rejected);
        return new ReportPeriodFigures(
            c.Revenue, fees, c.Revenue - fees, c.PaidBookings,
            c.PaidBookings == 0 ? 0 : Math.Round(c.Revenue / c.PaidBookings, 2),
            c.ByStatus.Values.Sum(),
            finished == 0 ? 0 : Math.Round(completed * 100m / finished, 1),
            finished == 0 ? 0 : Math.Round(cancelled * 100m / finished, 1),
            c.NewCustomers);
    }

    // ------------------------------------------------------------------ rows for the top providers and the matrices

    private async Task<List<ReportBookingRow>> BookingRowsAsync(DateOnly from, DateOnly next, CancellationToken ct)
    {
        var rows = await _db.Bookings.AsNoTracking()
            .Where(b => b.BookingDate >= from && b.BookingDate < next)
            .Select(b => new
            {
                b.BookingId, b.BookingDate, b.BookingTime, b.Status, b.PaymentStatus, b.TotalFee, b.ProviderId,
                b.Provider.User.FirstName, b.Provider.User.LastName, b.Provider.BusinessName, b.Provider.AvgRating, b.Provider.ReviewCount
            })
            .ToListAsync(ct);
        return rows.Select(r => new ReportBookingRow(r.BookingId, r.BookingDate, r.BookingTime, r.Status, r.PaymentStatus, r.TotalFee,
            r.ProviderId, $"{r.FirstName} {r.LastName}".Trim(), string.IsNullOrWhiteSpace(r.BusinessName) ? null : r.BusinessName,
            r.AvgRating, r.ReviewCount)).ToList();
    }

    private async Task<List<ReportLineRow>> LineRowsAsync(DateOnly from, DateOnly next, CancellationToken ct)
    {
        var rows = await _db.BookingServices.AsNoTracking()
            .Where(bs => bs.Booking.BookingDate >= from && bs.Booking.BookingDate < next)
            .Select(bs => new { bs.Booking.BookingDate, bs.Booking.Status, bs.Booking.PaymentStatus, bs.Service.Category.CategoryName, bs.PriceSnapshot })
            .ToListAsync(ct);
        return rows.Select(r => new ReportLineRow(r.BookingDate, r.Status, r.PaymentStatus, r.CategoryName, r.PriceSnapshot)).ToList();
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
