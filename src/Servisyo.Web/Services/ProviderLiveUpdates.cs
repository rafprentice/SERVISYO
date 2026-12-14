using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Hubs;

namespace Servisyo.Web.Services;

/// Live provider details: when something customers can see about a provider changes (the provider saved it, or an
/// administrator approved, suspended, decided a day off or moderated a review), every open page hears
/// "providerChanged" { providerId, what }. Find Services, Book Provider, the customer dashboard and My Bookings then
/// ask the server for their fresh copy - the message itself carries no details. Same connection as the live bookings.
/// Never throws: the change is already saved, and a page that misses the message shows it on its next refresh.
public interface IProviderLiveUpdates
{
    /// what: one of the ProviderChange words.
    Task ChangedAsync(int providerId, string what);

    /// The provider is the signed-in user (the provider's own pages).
    Task ChangedByUserAsync(int providerUserId, string what);

    /// The provider of a booking (a review was left on it).
    Task ChangedForBookingAsync(int bookingId, string what);

    /// The provider of a review (an administrator moderated it).
    Task ChangedForReviewAsync(int reviewId, string what);

    /// The provider of a profile change request (an administrator approved it).
    Task ChangedForRequestAsync(int requestId, string what);
}

public static class ProviderChange
{
    public const string Profile = "profile";
    public const string Services = "services";
    public const string Availability = "availability";
    public const string Status = "status";
    public const string Rating = "rating";
}

public class ProviderLiveUpdates : IProviderLiveUpdates
{
    private readonly IHubContext<BookingHub> _hub;
    private readonly ServisyoDbContext _db;
    private readonly ILogger<ProviderLiveUpdates> _logger;

    public ProviderLiveUpdates(IHubContext<BookingHub> hub, ServisyoDbContext db, ILogger<ProviderLiveUpdates> logger)
    {
        _hub = hub;
        _db = db;
        _logger = logger;
    }

    public async Task ChangedAsync(int providerId, string what)
    {
        if (providerId <= 0) return;
        try
        {
            await _hub.Clients.All.SendAsync(BookingHub.ProviderChangedEvent, new { providerId, what });
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not push the change ({What}) of provider {ProviderId}.", what, providerId);
        }
    }

    public Task ChangedByUserAsync(int providerUserId, string what) =>
        FindAndSendAsync(_db.Providers.Where(p => p.UserId == providerUserId).Select(p => p.ProviderId), what);

    public Task ChangedForBookingAsync(int bookingId, string what) =>
        FindAndSendAsync(_db.Bookings.Where(b => b.BookingId == bookingId).Select(b => b.ProviderId), what);

    public Task ChangedForReviewAsync(int reviewId, string what) =>
        FindAndSendAsync(_db.Reviews.Where(r => r.ReviewId == reviewId).Select(r => r.Booking.ProviderId), what);

    public Task ChangedForRequestAsync(int requestId, string what) =>
        FindAndSendAsync(_db.NameChangeRequests.Where(r => r.RequestId == requestId).Select(r => r.ProviderId), what);

    private async Task FindAndSendAsync(IQueryable<int> providerIds, string what)
    {
        int providerId;
        try
        {
            providerId = await providerIds.FirstOrDefaultAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not find the provider for a live change ({What}).", what);
            return;
        }
        await ChangedAsync(providerId, what);
    }
}
