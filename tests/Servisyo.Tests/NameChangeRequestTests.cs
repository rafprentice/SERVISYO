using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Servisyo.Web.Data;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;
using Xunit;

namespace Servisyo.Tests;

/// Database v2.8: an approved provider's name is locked, so they REQUEST a name change and an administrator
/// approves (the new name is copied to USERS) or rejects it. One waiting request per provider; every answer is an
/// ADMIN_ACTIONS row the request points to.
/// Database v2.14: a PROFILE change request (name, business name, phone, address, base fee); the middle name is optional.
public class NameChangeRequestTests
{
    /// Records what would have been pushed to the open pages (SignalR).
    private sealed class FakeNameChangeLive : INameChangeLiveUpdates
    {
        public List<(int ProviderId, int ProviderUserId, string What)> Sent { get; } = new();
        public Task NameChangeChangedAsync(int providerId, int providerUserId, string what)
        {
            Sent.Add((providerId, providerUserId, what));
            return Task.CompletedTask;
        }
    }

    private sealed record World(ServisyoDbContext Db, NameChangeRequestService Svc, User AdminUser, Provider Mary, Provider Liza,
        Provider Applicant, Customer Ana, FakeNameChangeLive Live);

    private static User NewUser(string first, string? middle, string last, string role, string status = AccountStatuses.Active) => new()
    {
        FirstName = first, MiddleName = middle, LastName = last, Email = $"{Guid.NewGuid():N}@test.com", PasswordHash = "x",
        Role = role, AccountStatus = status
    };

    private static async Task<World> WorldAsync()
    {
        var db = new ServisyoDbContext(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var admin = NewUser("Ada", null, "Admin", Roles.Administrator);
        var mary = new Provider { BusinessName = "Mary Plumbing", ApprovalStatus = ApprovalStatuses.Approved, User = NewUser("Mary", "Cruz", "Reyes", Roles.ServiceProvider),
            Address = MaryAddress, BaseFee = 500m };
        mary.User.PhoneNumber = "09171234567";
        var liza = new Provider { BusinessName = "Liza Cleans", ApprovalStatus = ApprovalStatuses.Approved, User = NewUser("Liza", "Lim", "Tan", Roles.ServiceProvider),
            Address = LizaAddress, BaseFee = 800m };
        liza.User.PhoneNumber = "09181234567";
        var applicant = new Provider { BusinessName = "New Shop", ApprovalStatus = ApprovalStatuses.Pending, User = NewUser("Nico", "Dy", "Go", Roles.ServiceProvider) };
        var ana = new Customer { User = NewUser("Ana", null, "Santos", Roles.Customer) };
        db.Users.Add(admin);
        db.Providers.AddRange(mary, liza, applicant);
        db.Customers.Add(ana);
        await db.SaveChangesAsync();
        var live = new FakeNameChangeLive();
        return new(db, new NameChangeRequestService(db, null, live), admin, mary, liza, applicant, ana, live);
    }

    private static readonly string MaryAddress = CebuLocations.All[3].Full;      // Salinas Drive, Brgy. Lahug, Cebu City
    private static readonly string LizaAddress = CebuLocations.All[1].Full;

    /// Mary's saved profile with a new last name (Santos), as the pre-filled form sends it.
    private static NameChangeForm Form(string? first = "Mary", string? middle = "Cruz", string? last = "Santos", string? reason = "Married") =>
        new()
        {
            FirstName = first, MiddleName = middle, LastName = last, Reason = reason,
            BusinessName = "Mary Plumbing", PhoneNumber = "09171234567", Address = MaryAddress, BaseFee = 500m
        };

    /// Liza's saved profile with the given last name.
    private static NameChangeForm LizaForm(string last = "Uy") =>
        new()
        {
            FirstName = "Liza", MiddleName = "Lim", LastName = last, Reason = "Married",
            BusinessName = "Liza Cleans", PhoneNumber = "09181234567", Address = LizaAddress, BaseFee = 800m
        };

    private static async Task<int> PendingIdAsync(World w, Provider p) =>
        await w.Db.NameChangeRequests.Where(r => r.ProviderId == p.ProviderId && r.Status == NameChangeStatuses.Pending).Select(r => r.RequestId).SingleAsync();

    // ------------------------------------------------------------ the provider asks

    [Fact]
    public async Task ARequest_IsSavedAsPending_WithTheWholeRequestedProfile_AndPushedLive()
    {
        var w = await WorldAsync();

        var result = await w.Svc.RequestAsync(w.Mary.UserId, Form(first: "  Mary ", last: "Santos   Dela  Cruz", reason: "  Married  "));

        Assert.True(result.Done);
        Assert.Equal(NameChangeRules.Sent, result.Message);
        var saved = await w.Db.NameChangeRequests.AsNoTracking().SingleAsync();
        Assert.Equal(("Mary", "Cruz", "Santos Dela Cruz", "Married"), (saved.FirstName, saved.MiddleName, saved.LastName, saved.Reason));
        Assert.Equal(("Mary Plumbing", "09171234567", MaryAddress, 500m), (saved.BusinessName, saved.PhoneNumber, saved.Address, saved.BaseFee));
        Assert.True(saved.IsProfileRequest);
        Assert.Equal(NameChangeStatuses.Pending, saved.Status);
        Assert.Null(saved.DecidedByActionId);
        Assert.Equal(w.Mary.ProviderId, saved.ProviderId);
        // nothing changes on the account until an administrator approves
        Assert.Equal("Reyes", (await w.Db.Users.AsNoTracking().SingleAsync(u => u.UserId == w.Mary.UserId)).LastName);
        Assert.Equal((w.Mary.ProviderId, w.Mary.UserId, "requested"), Assert.Single(w.Live.Sent));
    }

    [Theory]
    [InlineData("", "Cruz", "Santos", "Married", "FirstName", NameChangeRules.FirstMissing)]
    [InlineData("Mary2", "Cruz", "Santos", "Married", "FirstName", InputRules.NameMessage)]
    [InlineData("Mary", "C", "Santos", "Married", "MiddleName", InputRules.MiddleNameTooShortMessage)]
    [InlineData("Mary", "Cruz2", "Santos", "Married", "MiddleName", InputRules.NameMessage)]
    [InlineData("Mary", "Cruz", "   ", "Married", "LastName", NameChangeRules.LastMissing)]
    [InlineData("Mary", "Cruz", "Santos", "  ", "Reason", NameChangeRules.ReasonMissing)]
    public async Task AWrongForm_SavesNothing_AndSaysWhichBox(string first, string middle, string last, string reason, string field, string message)
    {
        var w = await WorldAsync();

        var result = await w.Svc.RequestAsync(w.Mary.UserId, Form(first, middle, last, reason));

        Assert.Equal(NameChangeOutcome.Invalid, result.Outcome);
        Assert.Equal(message, result.FieldErrors[field]);
        Assert.Empty(w.Db.NameChangeRequests);
        Assert.Empty(w.Live.Sent);
    }

    /// Database v2.14: the middle name is optional, so a request may remove it.
    [Fact]
    public async Task TheMiddleName_IsOptional_AndMayBeRemoved()
    {
        var w = await WorldAsync();

        var result = await w.Svc.RequestAsync(w.Mary.UserId, Form(middle: "  ", last: "Reyes", reason: "No middle name on my ID"));

        Assert.True(result.Done, result.Message);
        Assert.Null((await w.Db.NameChangeRequests.AsNoTracking().SingleAsync()).MiddleName);
    }

    [Theory]
    [InlineData("BusinessName", "   ", NameChangeRules.BusinessMissing)]
    [InlineData("BusinessName", "12345", InputRules.BusinessNameMessage)]
    [InlineData("PhoneNumber", "", NameChangeRules.PhoneMissing)]
    [InlineData("PhoneNumber", "0917123", InputRules.PhoneMessage)]
    [InlineData("PhoneNumber", "08171234567", InputRules.PhoneMessage)]
    [InlineData("Address", "", NameChangeRules.AddressMissing)]
    [InlineData("Address", "Somewhere in Manila", CebuLocations.NotInListMessage)]
    public async Task TheBusinessDetails_FollowTheRegistrationRules(string field, string value, string message)
    {
        var w = await WorldAsync();
        var form = Form(last: "Reyes");
        typeof(NameChangeForm).GetProperty(field)!.SetValue(form, value);

        var result = await w.Svc.RequestAsync(w.Mary.UserId, form);

        Assert.Equal(NameChangeOutcome.Invalid, result.Outcome);
        Assert.Equal(message, result.FieldErrors[field]);
        Assert.Empty(w.Db.NameChangeRequests);
    }

    [Theory]
    [InlineData(null, BaseFeeRules.RequiredMessage)]
    [InlineData(0.0, BaseFeeRules.MinMessage)]
    [InlineData(-500.0, BaseFeeRules.MinMessage)]
    [InlineData(100000.01, BaseFeeRules.MaxMessage)]
    public async Task TheBaseFee_IsMoreThanZero_AndAtMost100000(double? fee, string message)
    {
        var w = await WorldAsync();
        var form = Form(last: "Reyes");
        form.BaseFee = (decimal?)fee;

        var result = await w.Svc.RequestAsync(w.Mary.UserId, form);

        Assert.Equal(message, result.FieldErrors["BaseFee"]);
        Assert.Empty(w.Db.NameChangeRequests);
    }

    [Fact]
    public async Task OnlyTheBusinessDetails_MayChange_AndAPlusSixtyThreeNumberIsSavedAs09()
    {
        var w = await WorldAsync();
        var form = Form(last: "Reyes", reason: "New number and a higher fee");
        form.PhoneNumber = "+639991234567";
        form.BaseFee = 650.505m;

        Assert.True((await w.Svc.RequestAsync(w.Mary.UserId, form)).Done);

        var saved = await w.Db.NameChangeRequests.AsNoTracking().SingleAsync();
        Assert.Equal(("09991234567", 650.51m), (saved.PhoneNumber, saved.BaseFee));         // centavos, like registration
        var section = (await w.Svc.GetSectionAsync(w.Mary.UserId))!;
        Assert.Equal(new[] { ProfileChanges.Phone, ProfileChanges.BaseFee }, section.Pending!.Changes.Select(c => c.Label));
        Assert.Equal(new ProfileChangeLine(ProfileChanges.BaseFee, "₱500.00", "₱650.51"), section.Pending.Changes[1]);
    }

    [Fact]
    public async Task AnOlderAddressThatIsNotInTheList_MayBeKept()
    {
        var w = await WorldAsync();
        w.Mary.Address = "123 Old Street, Cebu City";
        await w.Db.SaveChangesAsync();
        var form = Form();
        form.Address = "123 Old Street, Cebu City";

        Assert.True((await w.Svc.RequestAsync(w.Mary.UserId, form)).Done);
        Assert.Contains("123 Old Street, Cebu City", (await w.Svc.GetSectionAsync(w.Mary.UserId))!.AddressOptions);
    }

    [Fact]
    public async Task TooLong_IsRefused()
    {
        var w = await WorldAsync();

        var name = await w.Svc.RequestAsync(w.Mary.UserId, Form(last: new string('a', 101)));
        var reason = await w.Svc.RequestAsync(w.Mary.UserId, Form(reason: new string('a', 256)));

        Assert.Equal(NameChangeRules.TooLong, name.FieldErrors["LastName"]);
        Assert.Equal(NameChangeRules.ReasonTooLong, reason.FieldErrors["Reason"]);
        Assert.Empty(w.Db.NameChangeRequests);
    }

    [Fact]
    public async Task TheSameProfile_IsNotAChange_ButADifferentCapitalLetterIs()
    {
        var w = await WorldAsync();

        var same = await w.Svc.RequestAsync(w.Mary.UserId, Form(last: "  Reyes "));
        Assert.Equal(NameChangeOutcome.Invalid, same.Outcome);
        Assert.Equal(NameChangeRules.NothingChanged, same.Message);
        Assert.Empty(w.Db.NameChangeRequests);

        Assert.True((await w.Svc.RequestAsync(w.Mary.UserId, Form(last: "REYES", reason: "Capital letters"))).Done);
    }

    [Fact]
    public async Task OnlyOneRequest_CanWait_PerProvider_OthersAreNotAffected()
    {
        var w = await WorldAsync();
        Assert.True((await w.Svc.RequestAsync(w.Mary.UserId, Form())).Done);

        var second = await w.Svc.RequestAsync(w.Mary.UserId, Form(last: "Lopez"));
        var liza = await w.Svc.RequestAsync(w.Liza.UserId, LizaForm());

        Assert.Equal(NameChangeRules.OnePending, second.Message);
        Assert.True(liza.Done);
        Assert.Equal(2, await w.Db.NameChangeRequests.CountAsync());
    }

    [Fact]
    public async Task OnlyAnActiveApprovedProvider_CanAsk()
    {
        var w = await WorldAsync();
        var suspended = new Provider { BusinessName = "Off", ApprovalStatus = ApprovalStatuses.Approved,
            User = NewUser("Sam", "Lee", "Ong", Roles.ServiceProvider, AccountStatuses.Suspended) };
        w.Db.Providers.Add(suspended);
        await w.Db.SaveChangesAsync();

        foreach (var userId in new[] { w.Applicant.UserId, suspended.UserId, w.Ana.UserId, w.AdminUser.UserId, 999 })
        {
            var result = await w.Svc.RequestAsync(userId, Form("Someone", "Else", "Entirely"));
            Assert.Equal(NameChangeOutcome.NotAllowed, result.Outcome);
            Assert.Null(await w.Svc.GetSectionAsync(userId));
        }
        Assert.Empty(w.Db.NameChangeRequests);
    }

    [Fact]
    public async Task TheProvider_CanCancelOnlyTheirOwnWaitingRequest()
    {
        var w = await WorldAsync();
        await w.Svc.RequestAsync(w.Mary.UserId, Form());
        var id = await PendingIdAsync(w, w.Mary);

        var byLiza = await w.Svc.CancelAsync(w.Liza.UserId, id);
        Assert.Equal(NameChangeOutcome.NotFound, byLiza.Outcome);
        Assert.Single(w.Db.NameChangeRequests);

        var byMary = await w.Svc.CancelAsync(w.Mary.UserId, id);
        Assert.True(byMary.Done);
        Assert.Empty(w.Db.NameChangeRequests);
        Assert.Equal("cancelled", w.Live.Sent[^1].What);

        // a new request can be sent again
        Assert.True((await w.Svc.RequestAsync(w.Mary.UserId, Form(last: "Lopez"))).Done);
    }

    [Fact]
    public async Task AnAnsweredRequest_CannotBeCancelled()
    {
        var w = await WorldAsync();
        await w.Svc.RequestAsync(w.Mary.UserId, Form());
        var id = await PendingIdAsync(w, w.Mary);
        await w.Svc.DecideAsync(w.AdminUser.UserId, id, approve: false);

        Assert.Equal(NameChangeOutcome.NotFound, (await w.Svc.CancelAsync(w.Mary.UserId, id)).Outcome);
        Assert.Equal(NameChangeStatuses.Rejected, (await w.Db.NameChangeRequests.AsNoTracking().SingleAsync()).Status);
    }

    // ------------------------------------------------------------ the administrator answers

    [Fact]
    public async Task Approve_CopiesTheNewName_ToTheAccount_WithTheAdminLog()
    {
        var w = await WorldAsync();
        await w.Svc.RequestAsync(w.Mary.UserId, Form("Maria", "Cruz", "Santos"));
        var id = await PendingIdAsync(w, w.Mary);

        var result = await w.Svc.DecideAsync(w.AdminUser.UserId, id, approve: true);

        Assert.Equal(NameChangeDecisionOutcome.Success, result.Outcome);
        Assert.Equal("Profile updated for Mary Cruz Reyes: name.", result.Message);
        var user = await w.Db.Users.AsNoTracking().SingleAsync(u => u.UserId == w.Mary.UserId);
        Assert.Equal(("Maria", "Cruz", "Santos"), (user.FirstName, user.MiddleName, user.LastName));

        var request = await w.Db.NameChangeRequests.AsNoTracking().SingleAsync();
        Assert.Equal(NameChangeStatuses.Approved, request.Status);
        var log = await w.Db.AdminActions.AsNoTracking().SingleAsync(a => a.ActionId == request.DecidedByActionId);
        Assert.Equal(NameChangeRequestsSql.ApprovedActionType, log.ActionType);
        Assert.Equal(AdminTargetTypes.ServiceProvider, log.TargetType);
        Assert.Equal(w.Mary.ProviderId, log.TargetProviderId);
        Assert.Equal(w.AdminUser.UserId, log.AdminUserId);
        Assert.Equal("Mary Cruz Reyes: name 'Mary Cruz Reyes' to 'Maria Cruz Santos'", log.Reason);
        Assert.Equal((w.Mary.ProviderId, w.Mary.UserId, "approved"), w.Live.Sent[^1]);
    }

    [Fact]
    public async Task Approve_SavesEveryRequestedValue_WhereItLives()
    {
        var w = await WorldAsync();
        var form = Form(first: "Maria", middle: "", last: "Reyes", reason: "Moved and new number");
        form.BusinessName = "Maria Pipes & Plumbing";
        form.PhoneNumber = "09991234567";
        form.Address = CebuLocations.All[0].Full;
        form.BaseFee = 650m;
        await w.Svc.RequestAsync(w.Mary.UserId, form);

        var result = await w.Svc.DecideAsync(w.AdminUser.UserId, await PendingIdAsync(w, w.Mary), approve: true);

        Assert.Equal("Profile updated for Mary Cruz Reyes: name, business name, phone number, address, base fee.", result.Message);
        var p = await w.Db.Providers.AsNoTracking().Include(x => x.User).SingleAsync(x => x.ProviderId == w.Mary.ProviderId);
        Assert.Equal(("Maria", null, "Reyes", "09991234567"), (p.User.FirstName, p.User.MiddleName, p.User.LastName, p.User.PhoneNumber));
        Assert.Equal(("Maria Pipes & Plumbing", CebuLocations.All[0].Full, 650m), (p.BusinessName, p.Address, p.BaseFee));
        var log = await w.Db.AdminActions.AsNoTracking().SingleAsync();
        Assert.StartsWith("Mary Cruz Reyes: name 'Mary Cruz Reyes' to 'Maria Reyes'; business name 'Mary Plumbing' to 'Maria Pipes & Plumbing'; phone number", log.Reason);
        Assert.True(log.Reason!.Length <= 255);
    }

    [Fact]
    public async Task ANameOnlyRequest_FromBeforeV214_StillChangesOnlyTheName()
    {
        var w = await WorldAsync();
        w.Db.NameChangeRequests.Add(new ProviderNameChangeRequest
        {
            ProviderId = w.Mary.ProviderId, FirstName = "Mary", MiddleName = "Cruz", LastName = "Santos", Reason = "Married",
            Status = NameChangeStatuses.Pending, RequestedAt = DateTime.UtcNow
        });
        await w.Db.SaveChangesAsync();

        var row = Assert.Single((await w.Svc.GetListAsync(w.AdminUser.UserId, null, 1))!.Rows);
        Assert.False(row.IsProfileRequest);
        Assert.Equal(new[] { new ProfileChangeLine(ProfileChanges.Name, "Mary Cruz Reyes", "Mary Cruz Santos") }, row.Changes);

        var result = await w.Svc.DecideAsync(w.AdminUser.UserId, row.RequestId, approve: true);

        Assert.Equal("Name changed: Mary Cruz Reyes is now Mary Cruz Santos.", result.Message);
        var p = await w.Db.Providers.AsNoTracking().Include(x => x.User).SingleAsync(x => x.ProviderId == w.Mary.ProviderId);
        Assert.Equal(("Santos", "09171234567", "Mary Plumbing", 500m), (p.User.LastName, p.User.PhoneNumber, p.BusinessName, p.BaseFee));
        Assert.Equal("Mary Cruz Reyes to Mary Cruz Santos", (await w.Db.AdminActions.AsNoTracking().SingleAsync()).Reason);
    }

    [Fact]
    public async Task AHigherBaseFee_WarnsTheAdministrator_AboutCheaperActiveServices()
    {
        var w = await WorldAsync();
        var cat = new ServiceCategory { CategoryName = "Plumbing", IsActive = true };
        w.Db.ServiceCategories.Add(cat);
        await w.Db.SaveChangesAsync();
        foreach (var (name, price, active) in new[] { ("Leak Repair", 500m, true), ("Pipe Check", 600m, true), ("Old Job", 300m, false), ("Big Job", 900m, true) })
            w.Db.Services.Add(new Service { ProviderId = w.Mary.ProviderId, CategoryId = cat.CategoryId, ServiceName = name, Price = price, DurationMinutes = 60, IsActive = active });
        await w.Db.SaveChangesAsync();
        var form = Form(last: "Reyes", reason: "Higher costs");
        form.BaseFee = 700m;
        await w.Svc.RequestAsync(w.Mary.UserId, form);

        var row = Assert.Single((await w.Svc.GetListAsync(w.AdminUser.UserId, null, 1))!.Rows);

        Assert.Equal("2 active services are priced below the new base fee of ₱700.00. They keep their prices; a new or changed price must reach the new fee.", row.Warning);
        Assert.Equal(new ProfileChangeLine(ProfileChanges.BaseFee, "₱500.00", "₱700.00"), Assert.Single(row.Changes));
    }

    [Fact]
    public async Task Reject_KeepsTheName_AndIsAnsweredOnlyOnce()
    {
        var w = await WorldAsync();
        await w.Svc.RequestAsync(w.Mary.UserId, Form());
        var id = await PendingIdAsync(w, w.Mary);

        var result = await w.Svc.DecideAsync(w.AdminUser.UserId, id, approve: false);
        var again = await w.Svc.DecideAsync(w.AdminUser.UserId, id, approve: true);

        Assert.Equal(NameChangeDecisionOutcome.Success, result.Outcome);
        Assert.Equal(NameChangeDecisionOutcome.Invalid, again.Outcome);
        Assert.Contains("already rejected", again.Message);
        Assert.Equal("Reyes", (await w.Db.Users.AsNoTracking().SingleAsync(u => u.UserId == w.Mary.UserId)).LastName);
        var log = Assert.Single(w.Db.AdminActions);
        Assert.Equal(NameChangeRequestsSql.RejectedActionType, log.ActionType);
        Assert.Equal("rejected", w.Live.Sent[^1].What);
    }

    [Fact]
    public async Task OnlyAnActiveAdministrator_CanAnswer_AndAMissingRequestIsNotFound()
    {
        var w = await WorldAsync();
        await w.Svc.RequestAsync(w.Mary.UserId, Form());
        var id = await PendingIdAsync(w, w.Mary);
        var suspendedAdmin = NewUser("Old", null, "Admin", Roles.Administrator, AccountStatuses.Suspended);
        w.Db.Users.Add(suspendedAdmin);
        await w.Db.SaveChangesAsync();

        Assert.Equal(NameChangeDecisionOutcome.NotAllowed, (await w.Svc.DecideAsync(w.Mary.UserId, id, true)).Outcome);
        Assert.Equal(NameChangeDecisionOutcome.NotAllowed, (await w.Svc.DecideAsync(suspendedAdmin.UserId, id, true)).Outcome);
        Assert.Equal(NameChangeDecisionOutcome.NotFound, (await w.Svc.DecideAsync(w.AdminUser.UserId, 9999, true)).Outcome);
        Assert.Equal(NameChangeStatuses.Pending, (await w.Db.NameChangeRequests.AsNoTracking().SingleAsync()).Status);
        Assert.Empty(w.Db.AdminActions);
    }

    // ------------------------------------------------------------ what the pages show

    [Fact]
    public async Task MyProfile_ShowsTheWaitingRequest_ThenTheAnswer()
    {
        var w = await WorldAsync();

        var empty = (await w.Svc.GetSectionAsync(w.Mary.UserId))!;
        Assert.Equal("Mary Cruz Reyes", empty.CurrentName);
        Assert.True(empty.CanRequest);
        Assert.Null(empty.Pending);
        Assert.Null(empty.LastAnswer);
        Assert.Equal(("Mary", "Cruz", "Reyes"), (empty.Form.FirstName, empty.Form.MiddleName, empty.Form.LastName));
        // database v2.14: the pop-up starts from the whole saved profile
        Assert.Equal(("Mary Plumbing", "09171234567", MaryAddress, 500m), (empty.Form.BusinessName, empty.Form.PhoneNumber, empty.Form.Address, empty.Form.BaseFee));
        Assert.Equal(CebuLocations.All.Select(l => l.Full), empty.AddressOptions);

        await w.Svc.RequestAsync(w.Mary.UserId, Form());
        var waiting = (await w.Svc.GetSectionAsync(w.Mary.UserId))!;
        Assert.False(waiting.CanRequest);
        Assert.Equal("Mary Cruz Santos", waiting.Pending!.NewName);
        Assert.Equal(NameChangeRules.PendingLabel, waiting.Pending.Label);
        Assert.Equal(new[] { new ProfileChangeLine(ProfileChanges.Name, "Mary Cruz Reyes", "Mary Cruz Santos") }, waiting.Pending.Changes);

        await w.Svc.DecideAsync(w.AdminUser.UserId, await PendingIdAsync(w, w.Mary), approve: true);
        var answered = (await w.Svc.GetSectionAsync(w.Mary.UserId))!;
        Assert.True(answered.CanRequest);
        Assert.Null(answered.Pending);
        Assert.Equal(NameChangeRules.ApprovedLabel, answered.LastAnswer!.Label);
        Assert.Equal("Mary Cruz Santos", answered.CurrentName);
    }

    [Fact]
    public async Task AdminList_PendingFirst_OldestFirst_WithCountsPerTab()
    {
        var w = await WorldAsync();
        await w.Svc.RequestAsync(w.Liza.UserId, LizaForm());
        await w.Svc.RequestAsync(w.Mary.UserId, Form());
        // Liza asked first
        var lizaRequest = await w.Db.NameChangeRequests.SingleAsync(r => r.ProviderId == w.Liza.ProviderId);
        lizaRequest.RequestedAt = DateTime.UtcNow.AddHours(-2);
        await w.Db.SaveChangesAsync();

        var pending = (await w.Svc.GetListAsync(w.AdminUser.UserId, null, 1))!;
        Assert.Equal(NameChangeStatuses.Pending, pending.Status);
        Assert.Equal(new[] { "Liza Lim Tan", "Mary Cruz Reyes" }, pending.Rows.Select(r => r.CurrentName));
        Assert.All(pending.Rows, r => Assert.True(r.CanDecide));
        Assert.Equal((2, 0, 0), (pending.CountPending, pending.CountApproved, pending.CountRejected));

        await w.Svc.DecideAsync(w.AdminUser.UserId, lizaRequest.RequestId, approve: true);
        var approved = (await w.Svc.GetListAsync(w.AdminUser.UserId, "approved", 1))!;
        var row = Assert.Single(approved.Rows);
        Assert.Equal("Liza Lim Uy", row.CurrentName);           // the account already has the new name
        Assert.StartsWith("Approved by Ada on ", row.DecidedText);
        Assert.False(row.CanDecide);
        Assert.Equal(2, (await w.Svc.GetListAsync(w.AdminUser.UserId, "all", 1))!.Rows.Count);

        Assert.Null(await w.Svc.GetListAsync(w.Mary.UserId, null, 1));      // not an administrator
    }

    [Theory]
    [InlineData(null, "Pending")]
    [InlineData("nonsense", "Pending")]
    [InlineData("APPROVED", "Approved")]
    [InlineData("rejected", "Rejected")]
    [InlineData("All", "All")]
    public void Tabs_UnknownMeansPending(string? asked, string tab) => Assert.Equal(tab, NameChangeTabs.Normalize(asked));

    // ------------------------------------------------------------ the database model, the SQL and the design file

    private static IModel Model()
    {
        var db = new ServisyoDbContext(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        return db.GetService<IDesignTimeModel>().Model;
    }

    [Fact]
    public void TheTable_HasItsRules_OneWaitingRequestPerProvider_AndKeepsTheAdminHistory()
    {
        var entity = Model().FindEntityType(typeof(ProviderNameChangeRequest))!;
        Assert.Equal("PROVIDER_NAME_CHANGE_REQUESTS", entity.GetTableName());
        Assert.Equal(new[] { "REQUEST_ID", "PROVIDER_ID", "FIRST_NAME", "MIDDLE_NAME", "LAST_NAME", "REASON", "STATUS", "REQUESTED_AT", "DECIDED_BY_ACTION_ID",
                             "BUSINESS_NAME", "PHONE_NUMBER", "ADDRESS", "BASE_FEE" }.OrderBy(x => x),        // the last four: database v2.14
            entity.GetProperties().Select(p => p.GetColumnName()).OrderBy(x => x));
        Assert.Equal(155, entity.FindProperty(nameof(ProviderNameChangeRequest.BusinessName))!.GetMaxLength());
        Assert.Equal(11, entity.FindProperty(nameof(ProviderNameChangeRequest.PhoneNumber))!.GetMaxLength());
        Assert.Equal(255, entity.FindProperty(nameof(ProviderNameChangeRequest.Address))!.GetMaxLength());
        Assert.True(entity.FindProperty(nameof(ProviderNameChangeRequest.BaseFee))!.IsNullable);
        Assert.Equal(100, entity.FindProperty(nameof(ProviderNameChangeRequest.FirstName))!.GetMaxLength());
        Assert.False(entity.FindProperty(nameof(ProviderNameChangeRequest.Reason))!.IsNullable);
        Assert.True(entity.FindProperty(nameof(ProviderNameChangeRequest.MiddleName))!.IsNullable);

        var checks = entity.GetCheckConstraints().ToDictionary(c => c.Name!, c => c.Sql);
        Assert.Equal("[STATUS] IN ('Pending','Approved','Rejected')", checks["CK_PROVIDER_NAME_CHANGE_REQUESTS_STATUS"]);
        Assert.Equal(ServisyoDbContext.DayOffDecisionCheck, checks["CK_PROVIDER_NAME_CHANGE_REQUESTS_DECISION"]);
        Assert.Equal(ServisyoDbContext.NameChangeProfileCheck, checks[ProviderProfileSql.ProfileCheckName]);   // database v2.14

        var decision = Assert.Single(entity.GetForeignKeys(), f => f.PrincipalEntityType.ClrType == typeof(AdminAction));
        Assert.Equal(DeleteBehavior.Restrict, decision.DeleteBehavior);

        var onePending = Assert.Single(entity.GetIndexes(), i => i.GetDatabaseName() == ServisyoDbContext.NameChangeOnePendingIndex);
        Assert.True(onePending.IsUnique);
        Assert.Equal("[STATUS] = 'Pending'", onePending.GetFilter());
        Assert.Equal(new[] { nameof(ProviderNameChangeRequest.ProviderId) }, onePending.Properties.Select(p => p.Name));
    }

    [Fact]
    public void TheBell_KeepsEveryV27Line_AndAddsTheTwoNameChangeParts()
    {
        var v28 = NameChangeRequestsSql.GetNotifications28;
        Assert.All(DayOffRequestsSql.GetNotifications27.Split('\n').Select(l => l.TrimEnd('\r')), l => Assert.Contains(l, v28));
        Assert.Contains("N''name-change''", v28);
        Assert.Contains("N''name-change-new''", v28);
        Assert.Contains("WHERE @Role = N''Administrator'' AND n.STATUS = N''Pending''", v28);
        Assert.StartsWith("EXEC(N'CREATE OR ALTER ", v28);

        Assert.Equal(new[] { NameChangeRequestsSql.GetNotifications28 }, NameChangeRequestsSql.CreateAll);
        Assert.Equal(new[] { DayOffRequestsSql.GetNotifications27 }, NameChangeRequestsSql.RestoreOld);
        Assert.Contains(NameChangeStatuses.Approved, v28);
    }

    [Fact]
    public void TheDesignFile_IsOnV28_WithTheSameSql()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "sql", "DatabaseDesign-v2.sql"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var design = File.ReadAllText(Path.Combine(dir!.FullName, "docs", "sql", "DatabaseDesign-v2.sql")).Replace("\r\n", "\n");

        Assert.Matches(@"DATABASE DESIGN v2\.\d+", design);   // the newest version itself: MoneyColumnsTests
        Assert.Contains("WHAT CHANGED IN v2.8 (EF migration \"NameChangeRequests\")", design);
        Assert.Contains("CREATE TABLE PROVIDER_NAME_CHANGE_REQUESTS (", design);
        Assert.Contains("CONSTRAINT CK_PROVIDER_NAME_CHANGE_REQUESTS_STATUS CHECK (" + ServisyoDbContext.NameChangeStatusCheck + ")", design);
        Assert.Contains("CONSTRAINT CK_PROVIDER_NAME_CHANGE_REQUESTS_DECISION CHECK (" + ServisyoDbContext.NameChangeDecisionCheck + ")", design);
        Assert.Contains("CREATE UNIQUE INDEX " + ServisyoDbContext.NameChangeOnePendingIndex + " ON PROVIDER_NAME_CHANGE_REQUESTS (PROVIDER_ID) WHERE "
            + ServisyoDbContext.NameChangeOnePendingFilter, design);
        Assert.Matches(@"MigrationId LIKE N'%\[_\]\w+'", design);   // PART 0: the newest migration itself: MoneyColumnsTests
        // v2.12 and v2.14 changed usp_GetNotifications again: the design file has the v2.14 version (every v2.8 part is in it)
        var sql = ProviderProfileSql.GetNotifications;
        var body = sql["EXEC(N'".Length..sql.LastIndexOf("')", StringComparison.Ordinal)].Replace("''", "'");
        Assert.Contains(body.Replace("\r\n", "\n").Trim(), design);
        Assert.Contains("-- provider: the answer to a name change request (v2.8)", design);
    }

    [Fact]
    public void TheTools_KnowTheNewMigration()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !Directory.Exists(Path.Combine(dir.FullName, "tools"))) dir = dir.Parent;
        Assert.NotNull(dir);
        var add = File.ReadAllText(Path.Combine(dir!.FullName, "tools", "add-name-change-requests.ps1"));
        Assert.Contains(ServisyoDbContext.NameChangeOnePendingIndex, add);
        Assert.Contains("NameChangeRequestsSql.CreateAll[0]", add);
        Assert.Contains("NameChangeRequestsSql.RestoreOld[0]", add);
        var deploy = File.ReadAllText(Path.Combine(dir.FullName, "tools", "make-monster-deploy.ps1"));
        Assert.Matches(@"\$Latest = ""\w+""", deploy);   // the newest step itself: MoneyColumnsTests
        Assert.Contains("SET QUOTED_IDENTIFIER ON;", deploy);
    }
}
