using System.Data;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Models;

namespace Servisyo.Web.Services;

public enum ReviewReportOutcome { Success, NotAllowed, NotFound, Invalid, NoChange }

public record ReviewReportResult(ReviewReportOutcome Outcome, string Message)
{
    public bool Succeeded => Outcome == ReviewReportOutcome.Success;
}

/// "Report this review" (database v2.17). A provider reports one of their own VISIBLE reviews with a reason:
///  - the review becomes Flagged and waits on the administrators' Reviews page (Flagged tab), with the reason and date;
///  - like every Flagged review it no longer counts in the provider's rating until an administrator keeps it
///    (Flagged -> Visible) or hides it (-> Removed) - the existing moderation;
///  - one report per review: once reported (FLAGGED_AT filled) it cannot be reported again, also after "Keep".
/// The database checks that a report is complete (CK_REVIEWS_FLAG); trg_Reviews_RatingSync and trg_Reviews_Audit update
/// the rating and write the "status 'Visible' -> 'Flagged'" line as for any status change.
public interface IReviewReportService
{
    Task<ReviewReportResult> ReportAsync(int providerUserId, int reviewId, string? reason, CancellationToken ct = default);
}

public class ReviewReportService : IReviewReportService
{
    private readonly ServisyoDbContext _db;
    private readonly TimeProvider _clock;
    private readonly ILogger<ReviewReportService>? _logger;

    public ReviewReportService(ServisyoDbContext db, TimeProvider? clock = null, ILogger<ReviewReportService>? logger = null)
    {
        _db = db;
        _clock = clock ?? TimeProvider.System;
        _logger = logger;
    }

    public async Task<ReviewReportResult> ReportAsync(int providerUserId, int reviewId, string? reason, CancellationToken ct = default)
    {
        // 1. only an approved, active provider (the server checks it again: never the browser)
        var provider = await _db.Providers
            .Where(p => p.UserId == providerUserId && p.ApprovalStatus == ApprovalStatuses.Approved && p.User.AccountStatus == AccountStatuses.Active)
            .FirstOrDefaultAsync(ct);
        if (provider is null)
            return new(ReviewReportOutcome.NotAllowed, "Only an approved, active service provider can report a review.");

        // 2. the reason
        var clean = (reason ?? string.Empty).Trim();
        if (clean.Length == 0) return new(ReviewReportOutcome.Invalid, ReviewReportRules.ReasonRequired);
        if (clean.Length < ReviewReportRules.MinReasonLength) return new(ReviewReportOutcome.Invalid, ReviewReportRules.ReasonTooShort);
        if (clean.Length > ReviewReportRules.MaxReasonLength) return new(ReviewReportOutcome.Invalid, ReviewReportRules.ReasonTooLong);

        // 3. the review: theirs, still visible, never reported - checked and saved as ONE step
        var relational = _db.Database.IsRelational();
        await using var tx = relational ? await _db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct) : null;

        var review = await _db.Reviews.Include(r => r.Booking)
            .FirstOrDefaultAsync(r => r.ReviewId == reviewId && r.Booking.ProviderId == provider.ProviderId, ct);
        if (review is null)
            return new(ReviewReportOutcome.NotFound, "That review was not found among your reviews.");
        if (review.FlaggedAt is not null)
        {
            var when = review.FlaggedAt.Value.AddHours(8).ToString("MMM d, yyyy", CultureInfo.InvariantCulture);
            var state = review.Status == ReviewStatuses.Flagged ? "An administrator will look at it soon."
                : review.Status == ReviewStatuses.Visible ? "An administrator already decided to keep it." : "An administrator already hid it.";
            return new(ReviewReportOutcome.NoChange, $"You already reported this review on {when}. {state}");
        }
        if (review.Status != ReviewStatuses.Visible)
            return new(ReviewReportOutcome.NoChange, "This review is no longer shown, so it cannot be reported.");

        review.Status = ReviewStatuses.Flagged;
        review.FlagReason = clean;
        review.FlaggedAt = _clock.GetUtcNow().UtcDateTime;

        // the rating counts VISIBLE reviews only (the same rule as the moderation and trg_Reviews_RatingSync)
        var visible = await _db.Reviews.AsNoTracking()
            .Where(r => r.Booking.ProviderId == provider.ProviderId && r.ReviewId != review.ReviewId && r.Status == ReviewStatuses.Visible)
            .Select(r => (int)r.Rating)
            .ToListAsync(ct);
        provider.ReviewCount = visible.Count;
        provider.AvgRating = visible.Count == 0 ? null : Math.Round((decimal)visible.Sum() / visible.Count, 1, MidpointRounding.AwayFromZero);

        await _db.SaveChangesAsync(ct);
        if (tx is not null) await tx.CommitAsync(ct);

        _logger?.LogInformation("Provider {ProviderId} reported review {ReviewId}.", provider.ProviderId, review.ReviewId);
        return new(ReviewReportOutcome.Success,
            "Thank you. The review was reported and is out of your rating until an administrator decides to keep or hide it.");
    }
}
