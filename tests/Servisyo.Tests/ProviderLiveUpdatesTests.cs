using System.Text.Json;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Servisyo.Web.Data;
using Servisyo.Web.Hubs;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Xunit;

namespace Servisyo.Tests;

/// Live provider details: when something customers can see about a provider changes, every open page hears
/// "providerChanged" { providerId, what } and the pages that show that provider fetch their fresh copy.
public class ProviderLiveUpdatesTests
{
    // ---------------------------------------------------------------- a hub that records what is sent
    private sealed class Recorder : IClientProxy
    {
        public readonly List<(string Target, string Method, string Json)> Sent = new();
        public string Target = "";
        public bool Throw;
        public Task SendCoreAsync(string method, object?[] args, CancellationToken ct = default)
        {
            if (Throw) throw new InvalidOperationException("connection lost");
            Sent.Add((Target, method, JsonSerializer.Serialize(args[0])));
            return Task.CompletedTask;
        }
    }

    private sealed class FakeClients : IHubClients
    {
        public readonly Recorder R = new();
        private IClientProxy To(string target) { R.Target = target; return R; }
        public IClientProxy All => To("all");
        public IClientProxy AllExcept(IReadOnlyList<string> ids) => To("all-except");
        public IClientProxy Client(string id) => To("client:" + id);
        public IClientProxy Clients(IReadOnlyList<string> ids) => To("clients");
        public IClientProxy Group(string name) => To("group:" + name);
        public IClientProxy GroupExcept(string name, IReadOnlyList<string> ids) => To("group-except:" + name);
        public IClientProxy Groups(IReadOnlyList<string> names) => To("groups");
        public IClientProxy User(string id) => To("user:" + id);
        public IClientProxy Users(IReadOnlyList<string> ids) => To("users");
    }

    private sealed class Hub : IHubContext<BookingHub>
    {
        public readonly FakeClients C = new();
        public IHubClients Clients => C;
        public IGroupManager Groups => throw new NotSupportedException();
    }

    private static async Task<(ServisyoDbContext db, Hub hub, ProviderLiveUpdates live, Provider marco, Booking booking, Review review, ProviderNameChangeRequest request)> SetupAsync()
    {
        var db = new ServisyoDbContext(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        User U(string first, string role) => new() { FirstName = first, LastName = "Test", Email = $"{first}@test.com", PasswordHash = "x", Role = role, AccountStatus = AccountStatuses.Active };
        var other = new Provider { BusinessName = "Other", ApprovalStatus = ApprovalStatuses.Approved, User = U("other", Roles.ServiceProvider) };
        var marco = new Provider { BusinessName = "Marco Plumbing", ApprovalStatus = ApprovalStatuses.Approved, User = U("marco", Roles.ServiceProvider) };
        var ana = new Customer { User = U("ana", Roles.Customer) };
        db.AddRange(other, marco, ana);
        await db.SaveChangesAsync();
        var booking = new Booking { CustomerId = ana.CustomerId, ProviderId = marco.ProviderId, BookingDate = new DateOnly(2026, 12, 1), BookingTime = new TimeOnly(9, 0),
                                    TotalDurationMinutes = 60, TotalFee = 800m, Status = BookingStatuses.Completed, PaymentStatus = PaymentStatuses.Paid, RowVersion = new byte[] { 1 } };
        db.Bookings.Add(booking);
        await db.SaveChangesAsync();
        var review = new Review { BookingId = booking.BookingId, Rating = 5 };
        var request = new ProviderNameChangeRequest { ProviderId = marco.ProviderId, FirstName = "Marco", LastName = "Test", Reason = "new fee", Status = "Pending" };
        db.Reviews.Add(review);
        db.NameChangeRequests.Add(request);
        await db.SaveChangesAsync();
        var hub = new Hub();
        return (db, hub, new ProviderLiveUpdates(hub, db, NullLogger<ProviderLiveUpdates>.Instance), marco, booking, review, request);
    }

    private static string Payload(int providerId, string what) => JsonSerializer.Serialize(new { providerId, what });

    [Fact]
    public async Task Changed_IsSentToEveryOpenPage_WithOnlyTheProviderAndWhat()
    {
        var (_, hub, live, marco, _, _, _) = await SetupAsync();
        await live.ChangedAsync(marco.ProviderId, ProviderChange.Status);

        var sent = Assert.Single(hub.C.R.Sent);
        Assert.Equal(("all", "providerChanged", Payload(marco.ProviderId, "status")), sent);
        Assert.Equal("providerChanged", BookingHub.ProviderChangedEvent);
    }

    [Fact]
    public async Task TheProviderIsFound_FromTheUser_TheBooking_TheReview_OrTheRequest()
    {
        var (_, hub, live, marco, booking, review, request) = await SetupAsync();
        await live.ChangedByUserAsync(marco.UserId, ProviderChange.Services);
        await live.ChangedForBookingAsync(booking.BookingId, ProviderChange.Rating);
        await live.ChangedForReviewAsync(review.ReviewId, ProviderChange.Rating);
        await live.ChangedForRequestAsync(request.RequestId, ProviderChange.Profile);

        Assert.Equal(new[]
        {
            Payload(marco.ProviderId, "services"), Payload(marco.ProviderId, "rating"),
            Payload(marco.ProviderId, "rating"), Payload(marco.ProviderId, "profile")
        }, hub.C.R.Sent.Select(s => s.Json));
        Assert.All(hub.C.R.Sent, s => Assert.Equal("all", s.Target));
    }

    [Fact]
    public async Task NothingIsSent_ForAnUnknownProvider_AndALostConnectionNeverThrows()
    {
        var (_, hub, live, marco, _, _, _) = await SetupAsync();
        await live.ChangedByUserAsync(987654, ProviderChange.Profile);           // not a provider
        await live.ChangedForBookingAsync(987654, ProviderChange.Rating);
        await live.ChangedAsync(0, ProviderChange.Profile);
        Assert.Empty(hub.C.R.Sent);

        hub.C.R.Throw = true;
        await live.ChangedAsync(marco.ProviderId, ProviderChange.Profile);       // the change is saved already: no exception
    }

    // ---------------------------------------------------------------- every place that changes what customers see
    private static string Source(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "src", "Servisyo.Web"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(new[] { dir!.FullName, "src", "Servisyo.Web" }.Concat(parts).ToArray()));
    }

    [Theory]
    [InlineData("ProviderProfileController.cs", "await _providerLive.ChangedByUserAsync(userId, ProviderChange.Profile);", 1)]
    [InlineData("ProfilePhotoController.cs", "await _providerLive.ChangedByUserAsync(userId, ProviderChange.Profile);", 1)]
    [InlineData("ProviderServicesController.cs", "_providerLive.ChangedByUserAsync(userId, ProviderChange.Services);", 3)]      // add, on/off, edit
    [InlineData("ProviderAvailabilityController.cs", "_providerLive.ChangedByUserAsync(userId, ProviderChange.Availability);", 2)]   // hours, a day off removed
    [InlineData("AdminProvidersController.cs", "await _providerLive.ChangedAsync(providerId, ProviderChange.Status);", 1)]
    [InlineData("AdminProvidersController.cs", "await _providerLive.ChangedAsync(providerId, ProviderChange.Availability);", 2)]     // extra day off, request decided
    [InlineData("AdminApplicationsController.cs", "await _providerLive.ChangedAsync(providerId, ProviderChange.Status);", 1)]
    [InlineData("AdminNameChangesController.cs", "await _providerLive.ChangedForRequestAsync(requestId, ProviderChange.Profile);", 1)]
    [InlineData("AdminReviewsController.cs", "await _providerLive.ChangedForReviewAsync(form.ReviewId, ProviderChange.Rating);", 1)]
    [InlineData("CustomerReviewsController.cs", "await _providerLive.ChangedForBookingAsync(bookingId, ProviderChange.Rating);", 1)]
    public void EverySaveThatCustomersCanSee_SendsTheMessage(string controller, string call, int times)
    {
        Assert.Equal(times, Source("Controllers", controller).Split(call).Length - 1);
    }

    [Fact]
    public void ThePages_SayWhichProvidersTheyShow()
    {
        Assert.Contains("<div id=\"fs-results\" data-sv-provider-live=\"*\">", Source("Views", "FindServices", "Index.cshtml"));
        var book = Source("Views", "BookProvider", "Index.cshtml");
        Assert.Contains("data-provider-id=\"@Model.ProviderId\"", book);
        Assert.Contains("<ul class=\"sv-bp__services\" data-bp-services>", book);
        foreach (var part in new[] { "title", "notice", "who", "rating" }) Assert.Contains($"data-bp-live=\"{part}\"", book);
        Assert.Contains("data-sv-provider=\"@c.ProviderId\"", Source("Views", "CustomerBookings", "Index.cshtml"));
        Assert.Contains("data-sv-provider=\"@p.ProviderId\"", Source("Views", "Dashboard", "Customer.cshtml"));
        Assert.Equal(2, Source("Views", "ProviderServices", "Index.cshtml").Split("data-sv-basefee-live").Length - 1);

        var js = Source("wwwroot", "js", "live-bookings.js");
        Assert.Contains("connection.on(\"providerChanged\"", js);
        Assert.Contains("sv:provider-changed", Source("wwwroot", "js", "book-provider.js"));
    }
}
