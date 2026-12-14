using System.ComponentModel.DataAnnotations;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Servisyo.Web.Data;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;
using Xunit;

namespace Servisyo.Tests;

/// Database v2.15 (EF migration "AdminAccounts"): an administrator registers another administrator (Admin > Users >
/// "+ Register Admin"), the Admins tab with the self-lock guard, ADMIN_ACTIONS target ADMIN, trg_Users_Audit's
/// "Admin {name} registered a new Admin account: ..." line, and the Dashboard / Summary / Details monthly report.
/// The real trigger and CHECK behaviour is tested in SQL Server by self-tests 52 - 53 of docs/sql/DatabaseDesign-v2.sql
/// and by tools/add-admin-accounts.ps1.
public class AdminRegistrationTests
{
    private static ServisyoDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static User NewUser(string first, string last, string role, string status = AccountStatuses.Active, string? email = null) =>
        new()
        {
            FirstName = first, LastName = last, PasswordHash = "x", Role = role, AccountStatus = status,
            Email = email ?? $"{first}.{last}.{Guid.NewGuid():N}@test.com".ToLowerInvariant(), CreatedAt = new DateTime(2026, 1, 5)
        };

    private static async Task<(ServisyoDbContext db, AdminAccountService svc, User admin)> SetupAsync(string status = AccountStatuses.Active)
    {
        var db = NewDb();
        var admin = NewUser("Ada", "Lovelace", Roles.Administrator, status, "ada@servisyo.ph");
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        return (db, new AdminAccountService(db), admin);
    }

    private static AdminRegistrationViewModel Form(string name = "Nina Santos Cruz", string email = "Nina.Cruz@Example.com",
                                                   string password = "secret123", string? confirm = null) =>
        new() { FullName = name, Email = email, Password = password, ConfirmPassword = confirm ?? password };

    // ---------------------------------------------------------------- success
    [Fact]
    public async Task Register_SavesAnActiveAdministrator_WithAHashedPassword()
    {
        var (db, svc, admin) = await SetupAsync();
        var before = DateTime.UtcNow.AddSeconds(-1);

        var r = await svc.RegisterAsync(admin.UserId, Form("  Nina   Santos Cruz ", "  Nina.Cruz@Example.COM "));

        Assert.Equal(AdminRegistrationOutcome.Success, r.Outcome);
        Assert.Empty(r.FieldErrors);
        var u = await db.Users.SingleAsync(x => x.UserId == r.NewUserId);
        Assert.Equal(Roles.Administrator, u.Role);                    // "Administrator" is the database's word for Admin
        Assert.Equal(AccountStatuses.Active, u.AccountStatus);
        Assert.Equal("nina.cruz@example.com", u.Email);                // trimmed, lower case (the same as sign-up)
        Assert.Equal("Nina", u.FirstName);
        Assert.Null(u.MiddleName);
        Assert.Equal("Santos Cruz", u.LastName);
        Assert.False(u.EmailVerificationPending);
        Assert.InRange(u.CreatedAt, before, DateTime.UtcNow.AddSeconds(1));
        Assert.Equal(u.CreatedAt, u.LastActivityAt);                   // both "now" (UTC)
        Assert.NotEqual("secret123", u.PasswordHash);                  // never the password itself
        Assert.Equal(PasswordVerificationResult.Success, new PasswordHasher<User>().VerifyHashedPassword(u, u.PasswordHash, "secret123"));
        Assert.Equal("Nina Santos Cruz (nina.cruz@example.com) is now an administrator and can sign in.", r.Message);
    }

    // ---------------------------------------------------------------- v2.16: a middle initial is saved in MIDDLE_NAME
    [Theory]
    [InlineData("Ricardo M. Balsanilya", "Ricardo", "M.", "Balsanilya")]
    [InlineData("  Juan Carlos m.  Dela Cruz ", "Juan Carlos", "M.", "Dela Cruz")]       // two first names; lower case initial
    [InlineData("Ana B Reyes", "Ana", "B.", "Reyes")]                                     // an initial without its dot
    [InlineData("Nina Santos Cruz", "Nina", null, "Santos Cruz")]                         // no initial: as before
    public async Task Register_SavesAMiddleInitial_AsTheMiddleName(string typed, string first, string? middle, string last)
    {
        var (db, svc, admin) = await SetupAsync();
        var r = await svc.RegisterAsync(admin.UserId, Form(name: typed, email: "ricardo@example.com"));

        Assert.Equal(AdminRegistrationOutcome.Success, r.Outcome);
        var u = await db.Users.SingleAsync(x => x.UserId == r.NewUserId);
        Assert.Equal((first, middle, last), (u.FirstName, u.MiddleName, u.LastName));
        var shown = string.Join(" ", new[] { first, middle, last }.Where(x => x is not null));
        Assert.Equal($"{shown} (ricardo@example.com) is now an administrator and can sign in.", r.Message);
    }

    // ---------------------------------------------------------------- validation (the same rules as the page)
    [Theory]
    [InlineData("", "FullName")]
    [InlineData("Nina", "FullName")]                                  // first AND last name
    [InlineData("Nina 2Cruz", "FullName")]                            // no numbers
    [InlineData("Nina Cruz!", "FullName")]                            // no special characters
    [InlineData("Nina O'Brien", "FullName")]                          // letters and spaces only (the spec)
    public async Task Register_RefusesABadName(string name, string field)
    {
        var (db, svc, admin) = await SetupAsync();
        var r = await svc.RegisterAsync(admin.UserId, Form(name: name));
        Assert.Equal(AdminRegistrationOutcome.Invalid, r.Outcome);
        Assert.True(r.FieldErrors.ContainsKey(field), $"'{name}' should be refused");
        Assert.Equal(1, await db.Users.CountAsync());                 // nothing saved
    }

    [Theory]
    [InlineData("")]
    [InlineData("nina")]
    [InlineData("nina@")]
    [InlineData("nina@example")]
    [InlineData("nina @example.com")]
    public async Task Register_RefusesABadEmail(string email)
    {
        var (db, svc, admin) = await SetupAsync();
        var r = await svc.RegisterAsync(admin.UserId, Form(email: email));
        Assert.Equal(AdminRegistrationOutcome.Invalid, r.Outcome);
        Assert.True(r.FieldErrors.ContainsKey("Email"), $"'{email}' should be refused");
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Fact]
    public async Task Register_RefusesAnEmailThatIsAlreadyRegistered_InAnyCase()
    {
        var (db, svc, admin) = await SetupAsync();
        db.Users.Add(NewUser("Ana", "Reyes", Roles.Customer, email: "ana@test.com"));
        await db.SaveChangesAsync();

        var r = await svc.RegisterAsync(admin.UserId, Form(email: "  ANA@test.com "));
        Assert.Equal(AdminRegistrationOutcome.Invalid, r.Outcome);
        Assert.Equal("This email address is already registered.", r.FieldErrors["Email"]);
        Assert.Equal(AdminAccountRules.EmailTaken, r.FieldErrors["Email"]);
        Assert.Equal(2, await db.Users.CountAsync());

        // the live check the page asks while you type
        Assert.False(await svc.IsEmailAvailableAsync("Ana@Test.com"));
        Assert.False(await svc.IsEmailAvailableAsync("ada@servisyo.ph"));
        Assert.True(await svc.IsEmailAvailableAsync("new.person@test.com"));
        Assert.True(await svc.IsEmailAvailableAsync("  "));            // empty: "required" says it, not "taken"
    }

    [Theory]
    [InlineData("abc123", "abc123", "Password")]                      // fewer than 8
    [InlineData("abcdefgh", "abcdefgh", "Password")]                  // no number
    [InlineData("12345678", "12345678", "Password")]                  // no letter
    [InlineData("secret123", "secret124", "ConfirmPassword")]         // must match
    [InlineData("", "", "Password")]
    public async Task Register_RefusesAWeakOrMismatchedPassword(string password, string confirm, string field)
    {
        var (db, svc, admin) = await SetupAsync();
        var r = await svc.RegisterAsync(admin.UserId, Form(password: password, confirm: confirm));
        Assert.Equal(AdminRegistrationOutcome.Invalid, r.Outcome);
        Assert.True(r.FieldErrors.ContainsKey(field), $"'{password}' / '{confirm}' should be refused on {field}");
        Assert.Equal(1, await db.Users.CountAsync());
    }

    [Theory]
    [InlineData(AccountStatuses.Suspended)]
    [InlineData(AccountStatuses.Deactivated)]
    public async Task OnlyAnActiveAdministrator_CanRegister(string status)
    {
        var (db, svc, admin) = await SetupAsync(status);
        var r = await svc.RegisterAsync(admin.UserId, Form());
        Assert.Equal(AdminRegistrationOutcome.NotAllowed, r.Outcome);
        Assert.Equal(1, await db.Users.CountAsync());
        Assert.Null(await svc.GetRegistrationPageAsync(admin.UserId));
        Assert.Null(await svc.GetAdminsAsync(admin.UserId));
    }

    [Fact]
    public async Task ACustomerOrProvider_CannotRegisterAnAdministrator()
    {
        var (db, svc, _) = await SetupAsync();
        var ana = NewUser("Ana", "Reyes", Roles.Customer);
        var neo = NewUser("Neo", "Cruz", Roles.ServiceProvider);
        db.Users.AddRange(ana, neo);
        await db.SaveChangesAsync();

        foreach (var who in new[] { ana, neo })
        {
            var r = await svc.RegisterAsync(who.UserId, Form(email: $"x{who.UserId}@test.com"));
            Assert.Equal(AdminRegistrationOutcome.NotAllowed, r.Outcome);
        }
        Assert.Equal(1, await db.Users.CountAsync(u => u.Role == Roles.Administrator));
    }

    [Fact]
    public async Task TheRegistrationPage_NeverSendsThePasswordsBack()
    {
        var (_, svc, admin) = await SetupAsync();
        var page = await svc.GetRegistrationPageAsync(admin.UserId, Form());
        Assert.NotNull(page);
        Assert.Equal("Nina Santos Cruz", page!.Form.FullName);
        Assert.Equal("Nina.Cruz@Example.com", page.Form.Email);
        Assert.True(string.IsNullOrEmpty(page.Form.Password));
        Assert.True(string.IsNullOrEmpty(page.Form.ConfirmPassword));
    }

    // ---------------------------------------------------------------- the form's attributes = the live (hot and cold) checks
    [Fact]
    public void TheFormAttributes_AreTheRulesThePageChecksWhileYouType()
    {
        static List<ValidationResult> Check(AdminRegistrationViewModel f)
        {
            var results = new List<ValidationResult>();
            Validator.TryValidateObject(f, new ValidationContext(f), results, validateAllProperties: true);
            return results;
        }
        static bool Fails(AdminRegistrationViewModel f, string member) => Check(f).Any(r => r.MemberNames.Contains(member));

        Assert.Empty(Check(Form()));
        Assert.True(Fails(Form(name: ""), "FullName"));
        Assert.True(Fails(Form(name: "Nina 2"), "FullName"));
        Assert.True(Fails(Form(email: "nina@"), "Email"));
        Assert.True(Fails(Form(password: "short1"), "Password"));
        Assert.True(Fails(Form(password: "lettersonly"), "Password"));
        Assert.True(Fails(Form(confirm: "different1"), "ConfirmPassword"));

        // [Remote]: the page asks /admin/users/email-available while you type (jQuery unobtrusive validation)
        var email = typeof(AdminRegistrationViewModel).GetProperty(nameof(AdminRegistrationViewModel.Email))!;
        Assert.Contains(email.GetCustomAttributes(true), a => a.GetType().Name == "RemoteAttribute");
        // [Compare]: Confirm Password must match Password
        var confirm = typeof(AdminRegistrationViewModel).GetProperty(nameof(AdminRegistrationViewModel.ConfirmPassword))!;
        Assert.Contains(confirm.GetCustomAttributes(true), a => a is CompareAttribute c && c.OtherProperty == "Password");
    }

    [Theory]
    [InlineData("Nina Cruz", true)]
    [InlineData("  María  José Ñuñez ", true)]                       // accented letters are letters
    [InlineData("Nina", false)]
    [InlineData("Nina Cruz3", false)]
    [InlineData("Nina-Cruz Santos", false)]
    [InlineData("Nina_Cruz", false)]
    [InlineData("Ricardo M. Balsanilya", true)]                     // v2.16: a middle initial with its dot
    [InlineData("Juan Carlos M. Dela Cruz", true)]
    [InlineData("Ricardo M Balsanilya", true)]
    [InlineData("Ricardo M.Balsanilya", false)]                      // a space after the dot
    [InlineData("Ricardo Balsanilya M.", false)]                     // between the first and the last name only
    [InlineData("M. Ricardo Balsanilya", false)]
    [InlineData("Ricardo MA. Balsanilya", false)]                    // one letter
    [InlineData("Ricardo M. N. Balsanilya", false)]                  // one initial
    [InlineData("Ricardo M.. Balsanilya", false)]
    public void TheFullNameRule_IsLettersAndSpaces_FirstAndLast(string name, bool ok)
        => Assert.Equal(ok, AdminAccountRules.IsFullName(name.Trim()) && Regex.IsMatch(name, AdminAccountRules.FullName));
}

public class AdminAccountsListTests
{
    private static ServisyoDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static User NewUser(string first, string last, string role, string status = AccountStatuses.Active) =>
        new()
        {
            FirstName = first, LastName = last, PasswordHash = "x", Role = role, AccountStatus = status,
            Email = $"{first}.{last}@test.com".ToLowerInvariant(), CreatedAt = new DateTime(2026, 1, 5, 1, 0, 0)
        };

    private static async Task<(ServisyoDbContext db, AdminAccountService svc, User ada, User ben, User cy, User ana)> SetupAsync()
    {
        var db = NewDb();
        var ada = NewUser("Ada", "Lovelace", Roles.Administrator);
        var ben = NewUser("Ben", "Santos", Roles.Administrator);
        var cy = NewUser("Cy", "Reyes", Roles.Administrator, AccountStatuses.Suspended);
        var ana = NewUser("Ana", "Cruz", Roles.Customer);
        db.Users.AddRange(ada, ben, cy, ana);
        await db.SaveChangesAsync();
        return (db, new AdminAccountService(db), ada, ben, cy, ana);
    }

    [Fact]
    public async Task TheAdminsTab_ListsOnlyAdministrators_AndLocksTheOwnRow()
    {
        var (_, svc, ada, ben, cy, _) = await SetupAsync();
        var page = (await svc.GetAdminsAsync(ada.UserId))!;

        Assert.Equal(new[] { "Ada Lovelace", "Ben Santos", "Cy Reyes" }, page.Rows.Select(r => r.Name));
        Assert.Equal(1, page.CountCustomers);
        Assert.Equal(3, page.CountAdmins);
        Assert.Equal(2, page.CountActiveAdmins);

        var me = page.Rows.Single(r => r.UserId == ada.UserId);
        Assert.True(me.IsSelf);
        Assert.Empty(me.Actions);                                         // nothing clickable on the own row
        Assert.Equal(new[] { "Suspend", "Deactivate" }, me.LockedActions.Select(a => a.Label));   // shown disabled

        var other = page.Rows.Single(r => r.UserId == ben.UserId);
        Assert.False(other.IsSelf);
        Assert.Equal(new[] { "Suspend", "Deactivate" }, other.Actions.Select(a => a.Label));
        Assert.Empty(other.LockedActions);
        Assert.Equal(new[] { "Reactivate", "Deactivate" }, page.Rows.Single(r => r.UserId == cy.UserId).Actions.Select(a => a.Label));
        Assert.Equal("Jan 5, 2026 9:00 AM", me.RegisteredText);           // Cebu time
    }

    [Fact]
    public async Task AnAdministrator_CannotSuspendOrDeactivateTheirOwnAccount()
    {
        var (db, svc, ada, _, _, _) = await SetupAsync();
        foreach (var action in new[] { AccountAction.Suspend, AccountAction.Deactivate })
        {
            var r = await svc.ChangeStatusAsync(ada.UserId, ada.UserId, action, null);
            Assert.Equal(ChangeStatusOutcome.InvalidTransition, r.Outcome);
            Assert.Equal(AdminAccountRules.SelfLock, r.Message);
        }
        Assert.Equal(AccountStatuses.Active, (await db.Users.SingleAsync(u => u.UserId == ada.UserId)).AccountStatus);
        Assert.Empty(db.AdminActions);
    }

    [Fact]
    public async Task SuspendingAnotherAdministrator_SavesTheStatus_AndAnAdminTargetRow()
    {
        var (db, svc, ada, ben, _, _) = await SetupAsync();

        var r = await svc.ChangeStatusAsync(ada.UserId, ben.UserId, AccountAction.Suspend, "  Left the team  ");

        Assert.Equal(ChangeStatusOutcome.Success, r.Outcome);
        Assert.Equal("Ben Santos was suspended.", r.Message);
        Assert.Equal(AccountStatuses.Suspended, (await db.Users.SingleAsync(u => u.UserId == ben.UserId)).AccountStatus);
        var row = await db.AdminActions.SingleAsync();
        Assert.Equal((ada.UserId, "Account Suspended", AdminTargetTypes.Admin, (int?)ben.UserId, "Left the team"),
                     (row.AdminUserId, row.ActionType, row.TargetType, row.TargetAdminId, row.Reason));
        Assert.Null(row.TargetCustomerId);
        Assert.Null(row.TargetProviderId);
        Assert.Null(row.TargetReviewId);
        Assert.Null(row.TargetCategoryId);

        // Ben is suspended now: he can no longer act as an administrator
        var back = await svc.ChangeStatusAsync(ben.UserId, ada.UserId, AccountAction.Suspend, null);
        Assert.Equal(ChangeStatusOutcome.NotAllowed, back.Outcome);
        // and only the allowed changes work (a suspended account cannot be suspended again)
        Assert.Equal(ChangeStatusOutcome.InvalidTransition, (await svc.ChangeStatusAsync(ada.UserId, ben.UserId, AccountAction.Suspend, null)).Outcome);
        Assert.Equal(ChangeStatusOutcome.Success, (await svc.ChangeStatusAsync(ada.UserId, ben.UserId, AccountAction.Reactivate, null)).Outcome);
    }

    [Fact]
    public async Task TheAdminsPage_ChangesOnlyAdministratorAccounts()
    {
        var (db, svc, ada, _, _, ana) = await SetupAsync();
        var r = await svc.ChangeStatusAsync(ada.UserId, ana.UserId, AccountAction.Suspend, null);
        Assert.Equal(ChangeStatusOutcome.NotFound, r.Outcome);
        Assert.Equal(AccountStatuses.Active, (await db.Users.SingleAsync(u => u.UserId == ana.UserId)).AccountStatus);

        var tooLong = await svc.ChangeStatusAsync(ada.UserId, ana.UserId, AccountAction.Suspend, new string('x', 256));
        Assert.Equal(ChangeStatusOutcome.ReasonTooLong, tooLong.Outcome);
    }
}

public class AdminMonthlyReportTypeTests
{
    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(2026, 12, 10, 18, 30, 0, TimeSpan.Zero);   // Dec 11, 2:30 AM in Cebu
    }

    private static ServisyoDbContext NewDb() =>
        new(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);

    private static User NewUser(string first, string last, string role, DateTime created, string? middle = null) =>
        new() { FirstName = first, MiddleName = middle, LastName = last, Email = $"{first}.{last}@test.com".ToLowerInvariant(), PasswordHash = "x",
                Role = role, AccountStatus = AccountStatuses.Active, CreatedAt = created };

    [Theory]
    [InlineData(null, ReportType.Dashboard)]
    [InlineData("", ReportType.Dashboard)]
    [InlineData("nonsense", ReportType.Dashboard)]
    [InlineData("dashboard", ReportType.Dashboard)]
    [InlineData("Summary", ReportType.Summary)]
    [InlineData(" DETAILS ", ReportType.Details)]
    [InlineData("all", ReportType.All)]                               // v2.16: the three together
    [InlineData(" ALL ", ReportType.All)]
    public void TheTypeInTheAddress_IsRead(string? type, ReportType expected) => Assert.Equal(expected, ReportTypes.Parse(type));

    [Fact]
    public void TheHeading_NamesTheTypeAndTheMonth()
    {
        var vm = new AdminReportViewModel { Type = ReportType.Summary, MonthLabel = "December 2026", PlatformFeePercent = 10m };
        Assert.Equal("Monthly Summary Report · December 2026", vm.Heading);
        Assert.Equal("summary", vm.TypeKey);
        Assert.Equal("Platform Fee (10%)", vm.FeeLabel);
        Assert.Equal(new[] { "dashboard", "summary", "details", "matrix", "all" }, ReportTypes.All.Select(ReportTypes.Key));   // Matrix: v2.16 report enhancements

        // v2.16: All = Dashboard + Summary + Details in one document
        var all = new AdminReportViewModel { Type = ReportType.All, MonthLabel = "December 2026" };
        Assert.Equal("Monthly Combined Report · December 2026", all.Heading);
        Assert.Equal("all", all.TypeKey);
        Assert.Equal("All (Dashboard + Summary + Details + Matrix)", ReportTypes.Label(ReportType.All));
        Assert.Equal("Summary", ReportTypes.Label(ReportType.Summary));
        Assert.True(ReportTypes.ShowsDashboard(ReportType.All) && ReportTypes.ShowsSummary(ReportType.All) && ReportTypes.ShowsDetails(ReportType.All) && ReportTypes.ShowsMatrix(ReportType.All));
        Assert.False(ReportTypes.ShowsDetails(ReportType.Summary) || ReportTypes.ShowsSummary(ReportType.Details) || ReportTypes.ShowsDashboard(ReportType.Details));
    }

    [Fact]
    public async Task All_HasTheDetailsLinesToo_TheSummaryDoesNot()
    {
        var db = NewDb();
        var admin = NewUser("Ada", "Lovelace", Roles.Administrator, new DateTime(2026, 1, 2));
        var ana = new Customer { User = NewUser("Ana", "Cruz", Roles.Customer, new DateTime(2026, 12, 3)) };
        var nina = new Provider { BusinessName = "Nina's Cleaning", ApprovalStatus = ApprovalStatuses.Approved,
                                  User = NewUser("Nina", "Lim", Roles.ServiceProvider, new DateTime(2026, 5, 1)) };
        var cleaning = new ServiceCategory { CategoryName = "Cleaning" };
        db.AddRange(admin, ana, nina, cleaning);
        await db.SaveChangesAsync();
        var deep = new Service { ProviderId = nina.ProviderId, CategoryId = cleaning.CategoryId, ServiceName = "Deep Cleaning", Price = 1500m };
        db.Services.Add(deep);
        await db.SaveChangesAsync();
        var b = new Booking { CustomerId = ana.CustomerId, ProviderId = nina.ProviderId, BookingDate = new DateOnly(2026, 12, 4), BookingTime = new TimeOnly(9, 0),
                              TotalDurationMinutes = 60, TotalFee = 1500m, Status = BookingStatuses.Completed, PaymentStatus = PaymentStatuses.Paid, RowVersion = new byte[] { 1 } };
        b.Services.Add(new BookingService { ServiceId = deep.ServiceId, PriceSnapshot = 1500m, DurationMinutesSnapshot = 60 });
        db.Bookings.Add(b);
        await db.SaveChangesAsync();
        var svc = new AdminReportService(db, null, new FixedClock());

        var all = (await svc.GetMonthlyAsync(admin.UserId, "2026-12", "all")).Report!;
        Assert.Equal(ReportType.All, all.Type);
        Assert.Equal("Monthly Combined Report · December 2026", all.Heading);
        Assert.Single(all.BookingLines);
        Assert.Equal(150m, all.BookingLines[0].PlatformFee);
        Assert.Equal(new[] { "Ana Cruz" }, all.Registrations.Select(r => r.Name));
        Assert.Equal(1500m, all.TotalRevenue);                              // the Dashboard / Summary figures are there too
        Assert.Equal(1, all.TotalBookings);

        var summary = (await svc.GetMonthlyAsync(admin.UserId, "2026-12", "summary")).Report!;
        Assert.Empty(summary.BookingLines);
        Assert.Empty(summary.Registrations);
    }

    [Fact]
    public async Task TheMonthList_GoesFromThisMonth_DownToJanuary2026()
    {
        var db = NewDb();
        var admin = NewUser("Ada", "Lovelace", Roles.Administrator, new DateTime(2026, 3, 1));
        db.Users.Add(admin);
        await db.SaveChangesAsync();
        var svc = new AdminReportService(db, null, new FixedClock());

        var r = (await svc.GetMonthlyAsync(admin.UserId, null, null)).Report!;
        Assert.Equal("2026-12", r.MonthKey);                                // "now" is December in Cebu time
        Assert.Equal(ReportType.Dashboard, r.Type);
        Assert.Equal(12, r.MonthOptions.Count);
        Assert.Equal(new ReportMonthOption("2026-12", "December 2026"), r.MonthOptions[0]);
        Assert.Equal(new ReportMonthOption("2026-01", "January 2026"), r.MonthOptions[^1]);

        // an older record (or an older chosen month) makes the list longer
        var r2 = (await svc.GetMonthlyAsync(admin.UserId, "2025-11", "summary")).Report!;
        Assert.Equal("2025-11", r2.MonthKey);
        Assert.Equal(ReportType.Summary, r2.Type);
        Assert.Equal("November 2025", r2.MonthOptions[^1].Label);
        Assert.Empty(r2.BookingLines);                                      // only Details lists the lines
    }

    [Fact]
    public async Task Details_ListsEveryBookingOfTheMonth_WithTheFeeOnlyForPaidOnes_AndEveryNewAccount()
    {
        var db = NewDb();
        var admin = NewUser("Ada", "Lovelace", Roles.Administrator, new DateTime(2026, 1, 2));
        var newAdmin = NewUser("Ben", "Santos", Roles.Administrator, new DateTime(2026, 11, 30, 17, 0, 0));   // Dec 1, 1:00 AM in Cebu
        var lateNov = NewUser("Cy", "Reyes", Roles.Customer, new DateTime(2026, 11, 30, 15, 0, 0));         // Nov 30, 11:00 PM in Cebu
        var ana = new Customer { User = NewUser("Ana", "Cruz", Roles.Customer, new DateTime(2026, 12, 3), "Maria") };
        var nina = new Provider { BusinessName = "Nina's Cleaning", ApprovalStatus = ApprovalStatuses.Approved,
                                  User = NewUser("Nina", "Lim", Roles.ServiceProvider, new DateTime(2026, 5, 1)) };
        var cleaning = new ServiceCategory { CategoryName = "Cleaning" };
        var cash = new Payment { MethodName = "Cash on Completion" };
        var gcash = new Payment { MethodName = "GCash" };
        db.AddRange(admin, newAdmin, lateNov, ana, nina, cleaning, cash, gcash);
        await db.SaveChangesAsync();
        var deep = new Service { ProviderId = nina.ProviderId, CategoryId = cleaning.CategoryId, ServiceName = "Deep Cleaning", Price = 1500m };
        db.Services.Add(deep);
        await db.SaveChangesAsync();

        Booking Book(DateOnly day, int hour, string status, string pay, decimal fee)
        {
            var b = new Booking { CustomerId = ana.CustomerId, ProviderId = nina.ProviderId, BookingDate = day, BookingTime = new TimeOnly(hour, 0),
                                  TotalDurationMinutes = 60, TotalFee = fee, Status = status, PaymentStatus = pay, RowVersion = new byte[] { 1 } };
            b.Services.Add(new BookingService { ServiceId = deep.ServiceId, PriceSnapshot = fee, DurationMinutesSnapshot = 60 });
            db.Bookings.Add(b);
            return b;
        }
        var paid = Book(new DateOnly(2026, 12, 4), 9, BookingStatuses.Completed, PaymentStatuses.Paid, 1500m);
        var waiting = Book(new DateOnly(2026, 12, 2), 14, BookingStatuses.Pending, PaymentStatuses.Unpaid, 800m);
        Book(new DateOnly(2026, 11, 28), 9, BookingStatuses.Completed, PaymentStatuses.Paid, 999m);          // another month
        await db.SaveChangesAsync();
        db.PaymentDetails.Add(new PaymentDetail { BookingId = paid.BookingId, PaymentId = gcash.PaymentId, PaymentStatus = PaymentRecordStatuses.Paid,
                                                  TransactionReference = "GCASH-48213907" });
        await db.SaveChangesAsync();

        var svc = new AdminReportService(db, null, new FixedClock());
        var r = (await svc.GetMonthlyAsync(admin.UserId, "2026-12", "details")).Report!;

        Assert.Equal("Monthly Details Report · December 2026", r.Heading);
        Assert.Equal(new[] { waiting.BookingId, paid.BookingId }, r.BookingLines.Select(b => b.BookingId));   // by date and time
        var w = r.BookingLines[0];
        Assert.Equal("Dec 2, 2026 2:00 PM", w.WhenText);
        Assert.Equal("Not paid yet", w.PaymentText);
        Assert.Null(w.PlatformFee);                                         // no fee before the customer pays
        var p = r.BookingLines[1];
        Assert.Equal("Ana Cruz", p.CustomerName);
        Assert.Equal("Deep Cleaning", p.Services);
        Assert.Equal("Cleaning", p.Categories);
        Assert.Equal("Nina Lim (Nina's Cleaning)", p.ProviderName);
        Assert.Equal("GCash · GCASH-48213907 (paid)", p.PaymentText);
        Assert.Equal(1500m, p.Amount);
        Assert.Equal(150m, p.PlatformFee);                                  // 10% of a paid booking
        Assert.Equal(BookingStatuses.Completed, p.Status);
        Assert.Equal(2300m, r.DetailsAmountTotal);
        Assert.Equal(1500m, r.DetailsPaidTotal);
        Assert.Equal(150m, r.DetailsFeeTotal);

        // registrations: the Cebu month (Ben's Dec 1 1:00 AM counts, Cy's Nov 30 11:00 PM does not)
        Assert.Equal(new[] { "Ben Santos", "Ana Maria Cruz" }, r.Registrations.Select(x => x.Name));
        Assert.Equal(new[] { "Admin", "Customer" }, r.Registrations.Select(x => x.Role));
        Assert.Equal("Dec 1, 2026 1:00 AM", r.Registrations[0].RegisteredText);
        Assert.Equal("ben.santos@test.com", r.Registrations[0].Email);
        Assert.Equal(AccountStatuses.Active, r.Registrations[0].Status);
        Assert.Equal(1, r.NewAdmins);
        Assert.Equal(1, r.NewCustomers);
    }
}

public class AdminAccountsSqlTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "sql", "DatabaseDesign-v2.sql"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
    }

    private static string Lf(string s) => s.Replace("\r\n", "\n").Trim();

    [Fact]
    public void TheTrigger_ChangesOnlyTheInsertLine_OfANewAdministrator()
    {
        var oldText = Lf(AdminAccountsSql.UsersAuditOld);
        var newText = Lf(AdminAccountsSql.UsersAudit);
        Assert.Equal(Lf(AuditStandardSql.UsersAudit), oldText);           // derived from the v2.10 trigger
        Assert.Contains("(v2.15: a new administrator)", newText);
        Assert.Contains("CASE WHEN i.ROLE = N'Administrator' AND @role = N'Administrator' AND @uid IS NOT NULL", newText);
        Assert.Contains("THEN CONCAT(N'Admin ', dbo.fn_GetFullName(@uid), N' registered a new Admin account: ',", newText);
        Assert.Contains("N' (', i.EMAIL, N').')", newText);
        Assert.Contains("ELSE CONCAT(@actor, N' created User #'", newText);  // every other new account: the standard line
        // everything else is the same: the UPDATE and DELETE lines and the session handling
        var oldLines = oldText.Split('\n').Where(l => !l.Contains("created User #")).ToList();
        var newLines = newText.Split('\n').ToList();
        Assert.All(oldLines.Where(l => l.Contains("updated User #") || l.Contains("deleted User #") || l.Contains("SESSION_CONTEXT")),
                   l => Assert.Contains(l, newLines));
    }

    [Fact]
    public void TheMigrationSql_RunsTheTriggerUp_AndRefusesDownWhileAdminRowsExist()
    {
        Assert.Single(AdminAccountsSql.CreateAll);
        Assert.Contains("trg_Users_Audit", AdminAccountsSql.CreateAll[0]);
        Assert.StartsWith("EXEC(N'", AdminAccountsSql.CreateAll[0].TrimStart());
        Assert.Equal(2, AdminAccountsSql.RestoreOld.Length);
        Assert.Contains("TARGET_TYPE = N''ADMIN''", AdminAccountsSql.DownGuard);          // inside EXEC(N'...'): quotes doubled
        Assert.Contains("THROW 50199", AdminAccountsSql.DownGuard);
        Assert.Equal(AdminAccountsSql.DownGuard, AdminAccountsSql.RestoreOld[0]);
    }

    [Fact]
    public void TheDesignFile_IsV215()
    {
        var design = File.ReadAllText(RepoFile("docs", "sql", "DatabaseDesign-v2.sql")).Replace("\r\n", "\n");
        Assert.Matches(@"DATABASE DESIGN v2\.\d+", design);                     // the newest version itself: ServicePriceLimitTests (v2.16)
        Assert.Contains("WHAT CHANGED IN v2.15 (EF migration \"AdminAccounts\")", design);
        Assert.Matches(@"MigrationId LIKE N'%\[_\]\w+'", design);               // PART 0: the newest migration itself: ServicePriceLimitTests
        Assert.Contains(Lf(AdminAccountsSql.UsersAudit), design);          // PART 5: exactly the migration's trigger
        Assert.DoesNotContain(Lf(AdminAccountsSql.UsersAuditOld), design);
        Assert.Contains("    TARGET_ADMIN_ID              INT             NULL,", design);
        Assert.Contains("CONSTRAINT FK_ADMIN_ACTIONS_USERS_TARGET_ADMIN_ID FOREIGN KEY (TARGET_ADMIN_ID) REFERENCES USERS(USER_ID)", design);
        Assert.Contains("CONSTRAINT CK_ADMIN_ACTIONS_TARGET_TYPE CHECK (" + ServisyoDbContext.AdminActionTargetTypeCheck + ")", design);
        Assert.Contains("CONSTRAINT CK_ADMIN_ACTIONS_TARGET CHECK (" + ServisyoDbContext.AdminActionTargetCheck + ")", design);
        Assert.Contains("CREATE INDEX IX_ADMIN_ACTIONS_TARGET_ADMIN_ID ON ADMIN_ACTIONS (TARGET_ADMIN_ID);", design);
        Assert.Contains("SET @t = N'52 ", design);
        Assert.Contains("SET @t = N'53 ", design);
        Assert.DoesNotContain(design, c => c > 127);                       // the design file stays plain ASCII
    }

    [Fact]
    public void TheTools_KnowTheNewMigration()
    {
        var script = File.ReadAllText(RepoFile("tools", "add-admin-accounts.ps1"));
        Assert.Contains("AdminAccounts", script);
        Assert.Contains("ProviderProfileRequests", script);                 // v2.14 must be in first
        Assert.Contains("AdminAccountsSql.CreateAll", script);
        Assert.Contains("AdminAccountsSql.RestoreOld", script);
        Assert.Contains("ROLLBACK", script);                                // the live test changes nothing

        var deploy = File.ReadAllText(RepoFile("tools", "make-monster-deploy.ps1"));
        Assert.Matches(@"\$Latest = ""\w+""", deploy);                           // the newest step itself: ServicePriceLimitTests (v2.16)
        Assert.Matches(@"Run tools\\add-[a-z-]+\.ps1 first", deploy);           // the newest script itself: ServicePriceLimitTests (v2.16)

        var check = File.ReadAllText(RepoFile("docs", "sql", "check-monster-before-deploy.sql"));
        Assert.Contains("MigrationId LIKE N'%[_]AdminAccounts'", check);
    }
}
