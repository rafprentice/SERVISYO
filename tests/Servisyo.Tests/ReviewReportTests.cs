using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;
using Xunit;

namespace Servisyo.Tests;

/// Database v2.17 (EF migration "ReviewReports"): "Report this review". A provider reports one of their own VISIBLE
/// reviews with a reason (10 - 500 characters); it becomes Flagged (out of the rating), and the administrators' Reviews
/// page shows the reason. One report per review. REVIEWS.FLAG_REASON / FLAGGED_AT + CK_REVIEWS_FLAG.
public class ReviewReportTests
{
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 15, 4, 0, 0, TimeSpan.Zero);   // Dec 15, 12:00 noon in Cebu
    }

    private static ServisyoDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private sealed record World(ServisyoDbContext Db, ReviewReportService Svc, Provider Marco, Provider Nina, Review Bad, Review Good, Review NinasReview, User Admin);

    private static async Task<World> WorldAsync(string marcoStatus = AccountStatuses.Active)
    {
        var db = NewDb();
        User U(string first, string role, string status = AccountStatuses.Active) =>
            new() { FirstName = first, LastName = "Test", Email = $"{first}@test.com".ToLowerInvariant(), PasswordHash = "x", Role = role, AccountStatus = status };
        var admin = U("Ada", Roles.Administrator);
        var marco = new Provider { BusinessName = "Marco Plumbing", ApprovalStatus = ApprovalStatuses.Approved, User = U("Marco", Roles.ServiceProvider, marcoStatus) };
        var nina = new Provider { BusinessName = "Nina's Cleaning", ApprovalStatus = ApprovalStatuses.Approved, User = U("Nina", Roles.ServiceProvider) };
        var ana = new Customer { User = U("Ana", Roles.Customer) };
        db.AddRange(admin, marco, nina, ana);
        await db.SaveChangesAsync();

        Booking B(Provider p, int day) => new()
        {
            CustomerId = ana.CustomerId, ProviderId = p.ProviderId, BookingDate = new DateOnly(2026, 12, day), BookingTime = new TimeOnly(9, 0),
            TotalDurationMinutes = 60, TotalFee = 800m, Status = BookingStatuses.Completed, PaymentStatus = PaymentStatuses.Paid, RowVersion = new byte[] { 1 }
        };
        var b1 = B(marco, 1); var b2 = B(marco, 2); var b3 = B(nina, 3);
        db.Bookings.AddRange(b1, b2, b3);
        await db.SaveChangesAsync();
        var bad = new Review { BookingId = b1.BookingId, Rating = 1, Comment = "Never showed up", CreatedAt = new DateTime(2026, 12, 2) };
        var good = new Review { BookingId = b2.BookingId, Rating = 5, Comment = "Great", CreatedAt = new DateTime(2026, 12, 3) };
        var ninas = new Review { BookingId = b3.BookingId, Rating = 4, CreatedAt = new DateTime(2026, 12, 4) };
        db.Reviews.AddRange(bad, good, ninas);
        await db.SaveChangesAsync();
        marco.AvgRating = 3.0m; marco.ReviewCount = 2;
        await db.SaveChangesAsync();
        return new(db, new ReviewReportService(db, new FixedClock()), marco, nina, bad, good, ninas, admin);
    }

    // ---------------------------------------------------------------- reporting
    [Fact]
    public async Task AReport_FlagsTheReview_WithItsReasonAndTime_AndTakesItOutOfTheRating()
    {
        var w = await WorldAsync();
        var r = await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, "  The job was done, see the completion photo.  ");

        Assert.Equal(ReviewReportOutcome.Success, r.Outcome);
        Assert.Contains("out of your rating until an administrator decides", r.Message);
        var review = await w.Db.Reviews.SingleAsync(x => x.ReviewId == w.Bad.ReviewId);
        Assert.Equal(ReviewStatuses.Flagged, review.Status);
        Assert.Equal("The job was done, see the completion photo.", review.FlagReason);                 // trimmed
        Assert.Equal(new DateTime(2026, 12, 15, 4, 0, 0), review.FlaggedAt);
        var marco = await w.Db.Providers.SingleAsync(p => p.ProviderId == w.Marco.ProviderId);
        Assert.Equal((5.0m, 1), (marco.AvgRating, marco.ReviewCount));                                   // only the 5-star one counts now
    }

    [Theory]
    [InlineData(null, "Please tell the administrator why you are reporting this review.")]
    [InlineData("    ", "Please tell the administrator why you are reporting this review.")]
    [InlineData("Too short", "Please write at least 10 characters so the administrator understands the reason.")]
    public async Task TheReason_IsRequired_AtLeast10Characters(string? reason, string message)
    {
        var w = await WorldAsync();
        var r = await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, reason);
        Assert.Equal((ReviewReportOutcome.Invalid, message), (r.Outcome, r.Message));
        Assert.Equal(ReviewStatuses.Visible, (await w.Db.Reviews.SingleAsync(x => x.ReviewId == w.Bad.ReviewId)).Status);
    }

    [Fact]
    public async Task TheReason_IsAtMost500Characters()
    {
        var w = await WorldAsync();
        Assert.Equal(ReviewReportOutcome.Invalid, (await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, new string('x', 501))).Outcome);
        Assert.Equal(ReviewReportOutcome.Success, (await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, new string('x', 500))).Outcome);
    }

    [Fact]
    public async Task AProvider_CanOnlyReportTheirOwnReviews()
    {
        var w = await WorldAsync();
        var r = await w.Svc.ReportAsync(w.Marco.UserId, w.NinasReview.ReviewId, "This is not even my customer.");
        Assert.Equal(ReviewReportOutcome.NotFound, r.Outcome);
        Assert.Equal(ReviewStatuses.Visible, (await w.Db.Reviews.SingleAsync(x => x.ReviewId == w.NinasReview.ReviewId)).Status);
        Assert.Equal(ReviewReportOutcome.NotAllowed, (await w.Svc.ReportAsync(w.Admin.UserId, w.Bad.ReviewId, "An admin is not a provider.")).Outcome);
    }

    [Theory]
    [InlineData(AccountStatuses.Suspended)]
    [InlineData(AccountStatuses.Deactivated)]
    public async Task ASuspendedOrDeactivatedProvider_CannotReport(string status)
    {
        var w = await WorldAsync(status);
        Assert.Equal(ReviewReportOutcome.NotAllowed, (await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, "The job was done properly.")).Outcome);
    }

    [Fact]
    public async Task AReviewIsReportedOnlyOnce_AlsoAfterTheAdministratorKeptIt()
    {
        var w = await WorldAsync();
        Assert.True((await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, "The job was done properly.")).Succeeded);

        var again = await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, "Reporting it a second time.");
        Assert.Equal((ReviewReportOutcome.NoChange, "You already reported this review on Dec 15, 2026. An administrator will look at it soon."), (again.Outcome, again.Message));

        var review = await w.Db.Reviews.SingleAsync(x => x.ReviewId == w.Bad.ReviewId);
        review.Status = ReviewStatuses.Visible;                                     // the administrator kept it
        await w.Db.SaveChangesAsync();
        var afterKeep = await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, "Reporting it a second time.");
        Assert.Equal("You already reported this review on Dec 15, 2026. An administrator already decided to keep it.", afterKeep.Message);
        Assert.Equal("The job was done properly.", (await w.Db.Reviews.SingleAsync(x => x.ReviewId == w.Bad.ReviewId)).FlagReason);   // the first reason stays
    }

    [Fact]
    public async Task AHiddenReview_CannotBeReported()
    {
        var w = await WorldAsync();
        var review = await w.Db.Reviews.SingleAsync(x => x.ReviewId == w.Bad.ReviewId);
        review.Status = ReviewStatuses.Removed;
        await w.Db.SaveChangesAsync();
        var r = await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, "The job was done properly.");
        Assert.Equal((ReviewReportOutcome.NoChange, "This review is no longer shown, so it cannot be reported."), (r.Outcome, r.Message));
    }

    // ---------------------------------------------------------------- what the provider and the administrator see
    [Fact]
    public void TheProvidersReviewLine_OffersTheButton_OrSaysWhereTheReportStands()
    {
        Assert.True(new ReviewItemViewModel { Status = ReviewStatuses.Visible }.CanReport);
        var waiting = new ReviewItemViewModel { Status = ReviewStatuses.Flagged, FlaggedAt = DateTime.UtcNow };
        Assert.False(waiting.CanReport);
        Assert.Equal("Reported · waiting for an administrator (not counted in your rating meanwhile)", waiting.ReportNote);
        var kept = new ReviewItemViewModel { Status = ReviewStatuses.Visible, FlaggedAt = DateTime.UtcNow };
        Assert.False(kept.CanReport);
        Assert.Equal("Reported · an administrator decided to keep this review", kept.ReportNote);
        Assert.Null(new ReviewItemViewModel { Status = ReviewStatuses.Visible }.ReportNote);
    }

    [Fact]
    public async Task TheProvidersProfile_StillListsTheReportedReview()
    {
        var w = await WorldAsync();
        await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, "The job was done properly.");
        var page = (await new ProviderProfileService(w.Db).GetAsync(w.Marco.UserId)).Page!;
        var line = Assert.Single(page.Reviews, r => r.ReviewId == w.Bad.ReviewId);
        Assert.Equal(ReviewStatuses.Flagged, line.Status);
        Assert.False(line.CanReport);
        Assert.True(Assert.Single(page.Reviews, r => r.ReviewId == w.Good.ReviewId).CanReport);
    }

    [Fact]
    public async Task TheAdministrator_SeesTheReasonAndDate_OnTheFlaggedTab()
    {
        var w = await WorldAsync();
        await w.Svc.ReportAsync(w.Marco.UserId, w.Bad.ReviewId, "The job was done properly.");
        var page = (await new ReviewModerationService(w.Db).GetReviewsAsync(w.Admin.UserId, new ReviewListQuery { Status = ReviewFilters.Flagged }))!;
        var card = Assert.Single(page.Cards);
        Assert.Equal((w.Bad.ReviewId, "The job was done properly.", new DateOnly(2026, 12, 15)), (card.ReviewId, card.FlagReason, card.FlaggedOn));
    }

    // ---------------------------------------------------------------- the database (v2.17)
    private static string Repo(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "sql", "DatabaseDesign-v2.sql"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray())).Replace("\r\n", "\n");
    }

    [Fact]
    public void TheCheck_IsAllOrNothing_AndTheReasonFitsTheColumn()
    {
        Assert.Equal("([FLAG_REASON] IS NULL AND [FLAGGED_AT] IS NULL) OR ([FLAG_REASON] IS NOT NULL AND [FLAGGED_AT] IS NOT NULL AND LEN(LTRIM([FLAG_REASON])) > 0)",
                     ServisyoDbContext.ReviewFlagCheck);
        Assert.Equal((10, 500), (ReviewReportRules.MinReasonLength, ReviewReportRules.MaxReasonLength));
    }

    [Fact]
    public void TheDesignFile_IsV217_WithTheColumnsTheCheckAndTwoSelfTests()
    {
        var design = Repo("docs", "sql", "DatabaseDesign-v2.sql");
        Assert.Contains("DATABASE DESIGN v2.17", design);
        Assert.Contains("WHAT CHANGED IN v2.17 (EF migration \"ReviewReports\")", design);
        Assert.Contains("MigrationId LIKE N'%[_]ReviewReports'", design);
        Assert.Contains("    FLAG_REASON                  NVARCHAR(500)   NULL,", design);
        Assert.Contains("    FLAGGED_AT                   DATETIME2       NULL,", design);
        Assert.Contains($"CONSTRAINT CK_REVIEWS_FLAG CHECK ({ServisyoDbContext.ReviewFlagCheck})", design);
        Assert.Contains("SET @t = N'56 ", design);
        Assert.Contains("SET @t = N'57 ", design);
        Assert.DoesNotContain(design, ch => ch >= 128);
    }

    [Fact]
    public void TheTools_KnowTheNewMigration()
    {
        var add = Repo("tools", "add-review-reports.ps1");
        Assert.Contains("[_]ServicePriceLimit", add);                    // v2.16 first
        Assert.Contains("\"CK_REVIEWS_FLAG\"", add);
        Assert.Contains("ROLLBACK", add);
        Assert.Contains("SERVISYO-before-v2.17-", add);
        var deploy = Repo("tools", "make-monster-deploy.ps1");
        Assert.Contains("$Latest = \"ReviewReports\"", deploy);
        Assert.Contains("add-review-reports.ps1", deploy);
        Assert.Contains("MigrationId LIKE N'%[_]ReviewReports'", Repo("docs", "sql", "check-monster-before-deploy.sql"));
    }

    [Fact]
    public void ThePages_HaveTheButtonTheDialogTheReasonBox_AndTheSummaryDonut()
    {
        var profile = Repo("src", "Servisyo.Web", "Views", "ProviderProfile", "Index.cshtml");
        Assert.Contains(">Report this review</button>", profile);
        Assert.Contains("<dialog class=\"sv-dialog\" id=\"pf-report-dialog\"", profile);
        Assert.Contains("name=\"reason\"", profile);
        Assert.Contains("<div class=\"sv-review__report\">", Repo("src", "Servisyo.Web", "Views", "AdminReviews", "Index.cshtml"));
        Assert.Contains("[HttpPost(\"reviews/{reviewId:int}/report\")]", Repo("src", "Servisyo.Web", "Controllers", "ProviderProfileController.cs"));
        var summary = Repo("src", "Servisyo.Web", "Views", "AdminReports", "Summary.cshtml");
        Assert.Contains("<h2>Bookings by Status</h2>\n            StatusDonut();", summary);
        Assert.Contains("<svg class=\"donut\"", summary);
    }
}
