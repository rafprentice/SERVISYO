using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;
using Xunit;

namespace Servisyo.Tests;

/// v2.16 report enhancements (no database change): the Dashboard's "vs last month", second card row and top providers,
/// and the Matrix report (Category x Month, Category x Status, Day x Time, Provider x Month). Everything is worked out
/// when the report opens; nothing is stored.
public class AdminReportMatrixTests
{
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 10, 18, 30, 0, TimeSpan.Zero);   // Dec 11, 2:30 AM in Cebu
    }

    private static ServisyoDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static User NewUser(string first, string last, string role, DateTime created) =>
        new() { FirstName = first, LastName = last, Email = $"{first}.{last}@test.com".ToLowerInvariant(), PasswordHash = "x",
                Role = role, AccountStatus = AccountStatuses.Active, CreatedAt = created };

    // ---------------------------------------------------------------- "vs last month"
    [Theory]
    [InlineData(110, 100, false, true, "▲ 10.0% vs Nov", ReportTone.Good)]
    [InlineData(90, 100, false, true, "▼ 10.0% vs Nov", ReportTone.Bad)]
    [InlineData(5, 0, false, true, "▲ new (0 in Nov)", ReportTone.Good)]
    [InlineData(0, 5, false, true, "▼ 100.0% vs Nov", ReportTone.Bad)]
    [InlineData(100.05, 100, false, true, "▲ <0.1% vs Nov", ReportTone.Good)]
    [InlineData(0, 0, false, true, "= same as Nov", ReportTone.Neutral)]
    [InlineData(2800, 2300, false, true, "▲ 21.7% vs Nov", ReportTone.Good)]
    [InlineData(12.5, 10, true, true, "▲ 2.5 pts vs Nov", ReportTone.Good)]            // a rate: percentage points
    [InlineData(10, 12.5, true, false, "▼ 2.5 pts vs Nov", ReportTone.Good)]           // cancellation rate going down = good
    [InlineData(50, 0, true, false, "▲ 50.0 pts vs Nov", ReportTone.Bad)]
    public void TheChange_SaysUpOrDown_InWordsAndTone(double current, double previous, bool points, bool upIsGood, string text, ReportTone tone)
    {
        var c = ReportChanges.Of((decimal)current, (decimal)previous, "Nov", upIsGood, points);
        Assert.Equal(text, c.Text);
        Assert.Equal(tone, c.Tone);
    }

    // ---------------------------------------------------------------- time slots and shading
    [Theory]
    [InlineData(6, 0, 0)]
    [InlineData(10, 59, 0)]
    [InlineData(11, 0, 1)]
    [InlineData(12, 59, 1)]
    [InlineData(13, 0, 2)]
    [InlineData(16, 59, 2)]
    [InlineData(17, 0, 3)]
    [InlineData(21, 30, 3)]
    public void TheTimeSlots_AreMorningNoonAfternoonEvening(int h, int m, int slot)
    {
        Assert.Equal(slot, ReportMatrices.Slot(new TimeOnly(h, m)));
        Assert.Equal(new[] { "Morning", "Noon", "Afternoon", "Evening" }, ReportMatrices.SlotNames);
    }

    [Fact]
    public void Shading_IsZeroForEmpty_AndOneToFourAgainstTheBiggestCell()
    {
        var mx = new ReportMatrix
        {
            Columns = new[] { "a", "b", "c", "d" },
            Rows = new[] { new ReportMatrixRow("x", null, new[] { new ReportMatrixCell(0, 0), new ReportMatrixCell(1, 5), new ReportMatrixCell(4, 0), new ReportMatrixCell(8, 9) }) }
        };
        Assert.Equal(8, mx.MaxCount);
        Assert.Equal(new[] { 0, 1, 2, 4 }, mx.Rows[0].Cells.Select(mx.Shade));
        Assert.Equal(new ReportMatrixCell(13, 14), mx.GrandTotal);
        Assert.Equal(new ReportMatrixCell(13, 14), mx.Rows[0].Total);
        Assert.Equal(0, new ReportMatrix().MaxCount);
    }

    // ---------------------------------------------------------------- one scenario through the whole report
    // Providers: Nina (Cleaning 1,500 and a Plumbing 500 service; rated 4.5 from 2 reviews), Marco (Plumbing 800), Leo (Electrical 1,000).
    // December: #1 Mon Dec 7 9:00 Nina, cleaning + plumbing 2,000, Completed, Paid
    //           #2 Tue Dec 8 2:00 PM Nina, cleaning 1,500, Cancelled, Unpaid
    //           #3 Sat Dec 12 11:30 AM Marco, 800, Accepted, Paid
    //           #4 Sun Dec 13 6:00 PM Leo, 1,000, Pending, Unpaid
    // November: Marco 800 and Nina 1,500, both Completed + Paid.  October: Marco 800, Completed + Paid.
    // June (outside the 6 months): Leo 1,000, Completed + Paid.
    private static async Task<(ServisyoDbContext db, AdminReportService svc, int adminId)> ScenarioAsync()
    {
        var db = NewDb();
        var admin = NewUser("Ada", "Admin", Roles.Administrator, new DateTime(2026, 1, 2));
        var ana = new Customer { User = NewUser("Ana", "Cruz", Roles.Customer, new DateTime(2026, 11, 2, 3, 0, 0)) };   // a November customer
        var ben = new Customer { User = NewUser("Ben", "Lim", Roles.Customer, new DateTime(2026, 12, 3, 3, 0, 0)) };    // a December customer
        Provider P(string first, string last, string business, decimal? rating, int reviews) => new()
        {
            BusinessName = business, ApprovalStatus = ApprovalStatuses.Approved, AvgRating = rating, ReviewCount = reviews,
            User = NewUser(first, last, Roles.ServiceProvider, new DateTime(2026, 5, 1))
        };
        var nina = P("Nina", "Reyes", "Nina's Cleaning", 4.5m, 2);
        var marco = P("Marco", "Diaz", "Marco Plumbing", null, 0);
        var leo = P("Leo", "Tan", "Leo Electric", null, 0);
        var cleaning = new ServiceCategory { CategoryName = "Cleaning" };
        var plumbing = new ServiceCategory { CategoryName = "Plumbing" };
        var electrical = new ServiceCategory { CategoryName = "Electrical" };
        db.AddRange(admin, ana, ben, nina, marco, leo, cleaning, plumbing, electrical);
        await db.SaveChangesAsync();

        Service S(Provider p, ServiceCategory c, string name, decimal price) =>
            new() { ProviderId = p.ProviderId, CategoryId = c.CategoryId, ServiceName = name, Price = price };
        var deep = S(nina, cleaning, "Deep Cleaning", 1500m);
        var sink = S(nina, plumbing, "Sink Fix", 500m);
        var pipe = S(marco, plumbing, "Pipe Repair", 800m);
        var wiring = S(leo, electrical, "Wiring", 1000m);
        db.Services.AddRange(deep, sink, pipe, wiring);
        await db.SaveChangesAsync();

        void B(Provider p, int y, int m, int d, int h, int min, string status, string pay, params Service[] services)
        {
            var b = new Booking
            {
                CustomerId = ana.CustomerId, ProviderId = p.ProviderId, BookingDate = new DateOnly(y, m, d), BookingTime = new TimeOnly(h, min),
                TotalDurationMinutes = 60, TotalFee = services.Sum(s => s.Price), Status = status, PaymentStatus = pay, RowVersion = new byte[] { 1 }
            };
            foreach (var s in services) b.Services.Add(new BookingService { ServiceId = s.ServiceId, PriceSnapshot = s.Price, DurationMinutesSnapshot = 60 });
            db.Bookings.Add(b);
        }
        B(nina, 2026, 12, 7, 9, 0, BookingStatuses.Completed, PaymentStatuses.Paid, deep, sink);
        B(nina, 2026, 12, 8, 14, 0, BookingStatuses.Cancelled, PaymentStatuses.Unpaid, deep);
        B(marco, 2026, 12, 12, 11, 30, BookingStatuses.Accepted, PaymentStatuses.Paid, pipe);
        B(leo, 2026, 12, 13, 18, 0, BookingStatuses.Pending, PaymentStatuses.Unpaid, wiring);
        B(marco, 2026, 11, 10, 9, 0, BookingStatuses.Completed, PaymentStatuses.Paid, pipe);
        B(nina, 2026, 11, 20, 10, 0, BookingStatuses.Completed, PaymentStatuses.Paid, deep);
        B(marco, 2026, 10, 5, 13, 0, BookingStatuses.Completed, PaymentStatuses.Paid, pipe);
        B(leo, 2026, 6, 3, 9, 0, BookingStatuses.Completed, PaymentStatuses.Paid, wiring);
        await db.SaveChangesAsync();
        return (db, new AdminReportService(db, null, new FixedClock()), admin.UserId);
    }

    [Fact]
    public async Task Dashboard_ComparesWithLastMonth_AndHasTheSecondCardRow()
    {
        var (_, svc, adminId) = await ScenarioAsync();
        var r = (await svc.GetMonthlyAsync(adminId, "2026-12", "dashboard")).Report!;

        Assert.Equal(("Nov", "November 2026"), (r.PreviousMonthShort, r.PreviousMonthLabel));
        Assert.Equal(new ReportPeriodFigures(2300m, 230m, 2070m, 2, 1150m, 2, 100m, 0m, 1), r.Previous);

        Assert.Equal((2800m, 2, 4, 1), (r.TotalRevenue, r.PaidBookings, r.TotalBookings, r.NewCustomers));
        Assert.Equal((50m, 50m), (r.CompletionRatePercent, r.CancellationRatePercent));   // out of 2 finished: 1 completed, 1 cancelled

        Assert.Equal("▲ 21.7% vs Nov", r.RevenueChange.Text);
        Assert.Equal("▲ 21.7% vs Nov", r.PlatformFeesChange.Text);
        Assert.Equal("= same as Nov", r.PaidBookingsChange.Text);
        Assert.Equal("▲ 100.0% vs Nov", r.TotalBookingsChange.Text);
        Assert.Equal(("▼ 50.0 pts vs Nov", ReportTone.Bad), (r.CompletionRateChange.Text, r.CompletionRateChange.Tone));
        Assert.Equal(("▲ 50.0 pts vs Nov", ReportTone.Bad), (r.CancellationRateChange.Text, r.CancellationRateChange.Tone));
        Assert.Equal("= same as Nov", r.NewCustomersChange.Text);

        Assert.Empty(r.Matrices);                          // only the Matrix report (and All) works out the matrices
    }

    [Fact]
    public async Task Dashboard_TopProviders_ByBookingsThenRevenue_WithTheirRating()
    {
        var (_, svc, adminId) = await ScenarioAsync();
        var top = (await svc.GetMonthlyAsync(adminId, "2026-12", "dashboard")).Report!.TopProviders;

        Assert.Equal(new[] { "Nina Reyes", "Marco Diaz", "Leo Tan" }, top.Select(t => t.Name));   // 2 bookings; then 1 with ₱800 before 1 with ₱0
        Assert.Equal(new ReportTopProvider(1, "Nina Reyes", "Nina's Cleaning", 2, 1, 2000m, 4.5m, 2), top[0]);
        Assert.Equal(new ReportTopProvider(2, "Marco Diaz", "Marco Plumbing", 1, 0, 800m, null, 0), top[1]);
        Assert.Equal(new[] { 1, 2, 3 }, top.Select(t => t.Rank));
    }

    [Fact]
    public async Task Matrix_IsItsOwnReportType_WithFourMatrices()
    {
        var (_, svc, adminId) = await ScenarioAsync();
        var r = (await svc.GetMonthlyAsync(adminId, "2026-12", "matrix")).Report!;

        Assert.Equal(ReportType.Matrix, r.Type);
        Assert.Equal("Monthly Matrix Report · December 2026", r.Heading);
        Assert.Equal(new[] { "Category × Month", "Category × Status", "Day × Time (busy hours)", "Provider × Month" }, r.Matrices.Select(m => m.Title));
        Assert.Empty(r.BookingLines);                      // the Details lines are not worked out for Matrix

        var all = (await svc.GetMonthlyAsync(adminId, "2026-12", "all")).Report!;
        Assert.Equal(4, all.Matrices.Count);
        Assert.NotEmpty(all.BookingLines);
    }

    [Fact]
    public async Task CategoryByMonth_CountsBookedServices_AndItsMonthTotalsAreTheMonthsRevenue()
    {
        var (_, svc, adminId) = await ScenarioAsync();
        var r = (await svc.GetMonthlyAsync(adminId, "2026-12", "matrix")).Report!;
        var mx = r.Matrices[0];

        Assert.Equal(new[] { "Jul 2026", "Aug 2026", "Sep 2026", "Oct 2026", "Nov 2026", "Dec 2026" }, mx.Columns);
        Assert.Equal(new[] { "Plumbing", "Cleaning", "Electrical" }, mx.Rows.Select(x => x.Label));      // 4, 3, 1 times booked
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 2 }, mx.Rows[0].Cells.Select(c => c.Count));
        Assert.Equal(new[] { 0m, 0m, 0m, 800m, 800m, 1300m }, mx.Rows[0].Cells.Select(c => c.Revenue));   // Dec: 500 (Nina) + 800 (Marco)
        Assert.Equal(new ReportMatrixCell(3, 3000m), mx.Rows[1].Total);                                   // the cancelled 1,500 is not revenue
        Assert.Equal(new ReportMatrixCell(1, 0m), mx.Rows[2].Total);                                      // June is outside the 6 months

        // a month's column adds up to that month's revenue in the trend
        Assert.Equal(r.Trend.Select(t => t.Revenue), mx.ColumnTotals.Select(c => c.Revenue));
        Assert.Equal(new ReportMatrixCell(8, 5900m), mx.GrandTotal);
        Assert.Equal("times booked", mx.CountWord);
    }

    [Fact]
    public async Task CategoryByStatus_HasTheSixStatusesAsColumns()
    {
        var (_, svc, adminId) = await ScenarioAsync();
        var mx = (await svc.GetMonthlyAsync(adminId, "2026-12", "matrix")).Report!.Matrices[1];

        Assert.Equal(new[] { "Pending", "Accepted", "In Progress", "Completed", "Cancelled", "Rejected" }, mx.Columns);
        Assert.Equal(new[] { "Cleaning", "Plumbing", "Electrical" }, mx.Rows.Select(x => x.Label));      // 2 (₱1,500), 2 (₱1,300), 1
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 0 }, mx.Rows[0].Cells.Select(c => c.Count));
        Assert.Equal(new ReportMatrixCell(1, 800m), mx.Rows[1].Cells[1]);                                 // Marco's accepted, paid job
        Assert.Equal(new ReportMatrixCell(1, 0m), mx.Rows[2].Cells[0]);
        Assert.Equal(new ReportMatrixCell(5, 2800m), mx.GrandTotal);
    }

    [Fact]
    public async Task DayByTime_HasEveryDayMondayFirst_AndTheFourSlots()
    {
        var (_, svc, adminId) = await ScenarioAsync();
        var mx = (await svc.GetMonthlyAsync(adminId, "2026-12", "matrix")).Report!.Matrices[2];

        Assert.Equal(new[] { "Monday", "Tuesday", "Wednesday", "Thursday", "Friday", "Saturday", "Sunday" }, mx.Rows.Select(x => x.Label));
        Assert.Equal(new ReportMatrixCell(1, 2000m), mx.Rows[0].Cells[0]);      // Mon Dec 7, 9:00 AM -> Morning
        Assert.Equal(new ReportMatrixCell(1, 0m), mx.Rows[1].Cells[2]);         // Tue Dec 8, 2:00 PM -> Afternoon
        Assert.Equal(new ReportMatrixCell(1, 800m), mx.Rows[5].Cells[1]);       // Sat Dec 12, 11:30 AM -> Noon
        Assert.Equal(new ReportMatrixCell(1, 0m), mx.Rows[6].Cells[3]);         // Sun Dec 13, 6:00 PM -> Evening
        Assert.Equal(new ReportMatrixCell(4, 2800m), mx.GrandTotal);            // bookings of December, not booked services
        Assert.Equal(new string?[] { "before 11 AM", "11 AM – 1 PM", "1 PM – 5 PM", "5 PM onward" }, mx.ColumnSubs);
    }

    [Fact]
    public async Task ProviderByMonth_ListsTheBusiest_AndTheMonthsAddUp()
    {
        var (_, svc, adminId) = await ScenarioAsync();
        var r = (await svc.GetMonthlyAsync(adminId, "2026-12", "matrix")).Report!;
        var mx = r.Matrices[3];

        Assert.Equal(new[] { "Nina Reyes", "Marco Diaz", "Leo Tan" }, mx.Rows.Select(x => x.Label));    // 3 (₱3,500), 3 (₱2,400), 1
        Assert.Equal("Nina's Cleaning", mx.Rows[0].Sub);
        Assert.Equal(new[] { 0, 0, 0, 1, 1, 1 }, mx.Rows[1].Cells.Select(c => c.Count));
        Assert.Equal(r.Trend.Select(t => t.Revenue), mx.ColumnTotals.Select(c => c.Revenue));
        Assert.Equal(new[] { 0, 0, 0, 1, 2, 4 }, mx.ColumnTotals.Select(c => c.Count));
    }

    [Fact]
    public void ProviderByMonth_FoldsTheRestIntoOneRow_SoTheTotalsStayComplete()
    {
        var months = new[] { new DateOnly(2026, 11, 1), new DateOnly(2026, 12, 1) };
        ReportBookingRow Row(int id, int provider, string name, int month, decimal fee, bool paid) =>
            new(id, new DateOnly(2026, month, 5), new TimeOnly(9, 0), BookingStatuses.Completed, paid ? PaymentStatuses.Paid : PaymentStatuses.Unpaid,
                fee, provider, name, null, null, 0);
        var rows = new[]
        {
            Row(1, 1, "Ana", 12, 100m, true), Row(2, 1, "Ana", 11, 100m, true),
            Row(3, 2, "Ben", 12, 300m, true), Row(4, 3, "Cy", 12, 50m, false)
        };
        var mx = ReportMatrices.ProviderByMonth(rows, months, top: 1);

        Assert.Equal(new[] { "Ana", "Other providers" }, mx.Rows.Select(x => x.Label));
        Assert.Equal("2 more providers", mx.Rows[1].Sub);
        Assert.Equal(new ReportMatrixCell(2, 300m), mx.Rows[1].Cells[1]);
        Assert.Equal(new ReportMatrixCell(4, 500m), mx.GrandTotal);
    }

    [Fact]
    public void TheView_PrintsTheMatrixPart_InLandscape_AndTheDashboardChart()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Servisyo.Web"))) dir = dir.Parent;
        var view = File.ReadAllText(Path.Combine(dir!.FullName, "src", "Servisyo.Web", "Views", "AdminReports", "Summary.cshtml"));

        Assert.Contains("DocHeader(\"Matrix\"); MatrixPart();", view);
        Assert.Equal(2, view.Split("<main class=\"page wide\">").Length - 1);                   // Details and Matrix
        Assert.Contains("var onlyWide = Model.Type is ReportType.Details or ReportType.Matrix;", view);
        Assert.Contains("RevenueChart();", view);
        Assert.Contains("Kpi(\"Cancellation Rate\"", view);
        Assert.Contains("<h2>Top 5 Providers</h2>", view);
    }
}
