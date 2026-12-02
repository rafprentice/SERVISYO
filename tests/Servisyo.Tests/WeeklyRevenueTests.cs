using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Helpers;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;
using Xunit;

namespace Servisyo.Tests;

/// The "Weekly Revenue" card: Monday 12:00 AM to Sunday 11:59 PM, Philippine time (UTC+8).
public class RevenueWeekTests
{
    private static DateTime D(string s) => DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

    [Theory]
    [InlineData("2026-10-12 00:00:00", "2026-10-12")]   // Monday midnight starts the week
    [InlineData("2026-10-14 10:00:00", "2026-10-12")]   // Wednesday
    [InlineData("2026-10-18 23:59:59", "2026-10-12")]   // Sunday 11:59:59 PM is still the same week
    [InlineData("2026-10-19 00:00:00", "2026-10-19")]   // ... and a second later a new week begins
    [InlineData("2026-11-01 12:00:00", "2026-10-26")]   // a Sunday whose week started in the previous month
    public void StartOf_IsMondayMidnight(string manilaNow, string monday)
    {
        Assert.Equal(D(monday), RevenueWeek.StartOf(D(manilaNow)));
    }

    [Fact]
    public void UtcRange_IsEightHoursEarlier_AndSevenDaysLong()
    {
        var (from, to) = RevenueWeek.UtcRange(new DateTime(2026, 10, 14, 10, 0, 0));
        Assert.Equal(new DateTime(2026, 10, 11, 16, 0, 0), from);   // Mon 12 Oct 00:00 in Cebu = Sun 11 Oct 16:00 UTC
        Assert.Equal(new DateTime(2026, 10, 18, 16, 0, 0), to);     // Mon 19 Oct 00:00 in Cebu (not included)
        Assert.Equal(DateTimeKind.Utc, from.Kind);
    }

    [Theory]
    [InlineData("2026-10-18 23:59:59", 1)]
    [InlineData("2026-10-18 23:00:00", 3600)]
    [InlineData("2026-10-19 00:00:00", 7 * 24 * 3600)]
    public void SecondsUntilReset_CountsToNextMonday(string manilaNow, int seconds)
    {
        Assert.Equal(seconds, RevenueWeek.SecondsUntilReset(D(manilaNow)));
    }

    [Theory]
    [InlineData("0", "₱0")]
    [InlineData("2900", "₱2,900")]
    [InlineData("650.5", "₱650.50")]
    public void Amount_IsWrittenInPesos(string amount, string text)
    {
        Assert.Equal(text, ServiceFormat.Peso(decimal.Parse(amount, System.Globalization.CultureInfo.InvariantCulture)));
    }
}

public class WeeklyRevenueDashboardTests
{
    private sealed class Clock(DateTimeOffset utc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => utc;
    }

    private static DateTimeOffset Utc(int month, int day, int hour, int minute = 0, int second = 0) =>
        new(2026, month, day, hour, minute, second, TimeSpan.Zero);

    private static ServisyoDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static Provider NewProvider(string first) => new()
    {
        BusinessName = first + "'s Services", ApprovalStatus = ApprovalStatuses.Approved,
        User = new User
        {
            FirstName = first, LastName = "Reyes", Email = $"{Guid.NewGuid():N}@test.com", PasswordHash = "x",
            Role = Roles.ServiceProvider, AccountStatus = AccountStatuses.Active
        }
    };

    private static Customer NewCustomer() => new()
    {
        User = new User
        {
            FirstName = "Elena", LastName = "Cruz", Email = $"{Guid.NewGuid():N}@test.com", PasswordHash = "x",
            Role = Roles.Customer, AccountStatus = AccountStatuses.Active
        }
    };

    private static Booking Job(Customer c, Provider p, string status, decimal fee, DateTimeOffset? completedUtc) => new()
    {
        Customer = c, Provider = p, BookingDate = new DateOnly(2026, 10, 12), BookingTime = new TimeOnly(9, 0),
        TotalDurationMinutes = 60, TotalFee = fee, Status = status, ServiceLocation = "12 Mango Ave",
        RowVersion = new byte[] { 1 },
        CompletedAt = completedUtc?.UtcDateTime,
        CompletionMessage = completedUtc is null ? null : "Done",
        CompletionPhotoUrl = completedUtc is null ? null : "/uploads/completion/x.jpg"
    };

    /// Wed 14 Oct 2026, 10:00 AM in Cebu. The week is Mon 12 Oct 12:00 AM - Sun 18 Oct 11:59 PM
    /// (= Sun 11 Oct 16:00 UTC up to Sun 18 Oct 16:00 UTC).
    private static readonly DateTimeOffset Wednesday = Utc(10, 14, 2);

    private static async Task<(ServisyoDbContext db, Provider me)> SeedAsync()
    {
        var db = NewDb();
        var me = NewProvider("Marco");
        var other = NewProvider("Ana");
        var c = NewCustomer();
        db.Bookings.AddRange(
            Job(c, me, BookingStatuses.Completed, 1200m, Utc(10, 11, 15, 59, 59)),  // Sun 11 Oct 11:59:59 PM: last week
            Job(c, me, BookingStatuses.Completed, 2000m, Utc(10, 11, 16)),          // Mon 12 Oct 12:00 AM: this week
            Job(c, me, BookingStatuses.Completed, 900m, Utc(10, 14, 1)),            // Wed 9:00 AM: this week
            Job(c, me, BookingStatuses.Completed, 500m, null),                       // completed before v2.11: no time
            Job(c, me, BookingStatuses.InProgress, 700m, null),                      // not finished
            Job(c, me, BookingStatuses.Cancelled, 800m, null),                       // cancelled
            Job(c, other, BookingStatuses.Completed, 5000m, Utc(10, 13, 2)));        // another provider's job
        await db.SaveChangesAsync();
        return (db, me);
    }

    [Fact]
    public async Task OnlyThisWeeksCompletedJobsOfThisProvider_AreAdded()
    {
        var (db, me) = await SeedAsync();
        var vm = (await new ProviderDashboardService(db, new Clock(Wednesday)).GetAsync(me.UserId)).Dashboard!;

        Assert.Equal(2900m, vm.WeeklyRevenue);                       // 2,000 + 900
        Assert.Equal(4 * 24 * 3600 + 14 * 3600, vm.WeeklyRevenueResetInSeconds);   // Wed 10:00 AM -> Mon 12:00 AM
    }

    [Fact]
    public async Task SundayAt1159PM_StillCounts_AndMondayMidnight_StartsAtZero()
    {
        var (db, me) = await SeedAsync();
        db.Bookings.Add(Job(await db.Customers.FirstAsync(), me, BookingStatuses.Completed, 350.5m, Utc(10, 18, 15, 59, 59)));
        await db.SaveChangesAsync();

        var sunday = (await new ProviderDashboardService(db, new Clock(Utc(10, 18, 15, 59, 59))).GetAsync(me.UserId)).Dashboard!;
        Assert.Equal(3250.5m, sunday.WeeklyRevenue);                // 2,000 + 900 + 350.50
        Assert.Equal(1, sunday.WeeklyRevenueResetInSeconds);

        var monday = (await new ProviderDashboardService(db, new Clock(Utc(10, 18, 16))).GetAsync(me.UserId)).Dashboard!;
        Assert.Equal(0m, monday.WeeklyRevenue);                     // ₱0 until a job is completed this week
    }

    [Fact]
    public async Task TheReset_DeletesNothing()
    {
        var (db, me) = await SeedAsync();
        var before = await db.Bookings.CountAsync();

        var monday = (await new ProviderDashboardService(db, new Clock(Utc(10, 18, 16))).GetAsync(me.UserId)).Dashboard!;

        Assert.Equal(0m, monday.WeeklyRevenue);
        Assert.Equal(before, await db.Bookings.CountAsync());
        Assert.Equal(6, await db.Bookings.CountAsync(b => b.ProviderId == me.ProviderId));
        Assert.Equal(4, await db.Bookings.CountAsync(b => b.ProviderId == me.ProviderId && b.Status == BookingStatuses.Completed));
        Assert.Equal(5, monday.RecentRequests.Count);                // Recent Booking Requests still lists the old jobs (top 5)
    }
}
