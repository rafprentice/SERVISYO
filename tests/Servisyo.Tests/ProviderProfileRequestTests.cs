using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Servisyo.Web.Data;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;
using Xunit;

namespace Servisyo.Tests;

/// Database v2.14 ("ProviderProfileRequests"): optional middle name, one service name per category, a price from the base
/// fee up, profile change requests, and Change Password on the provider's My Profile. The real database check is
/// tools\add-provider-profile.ps1 (it updates SERVISYO and tests it inside transactions that are rolled back); these
/// tests make sure the model, the SQL steps, the design file, the tools and the password card agree.
public class ProviderProfileRequestTests
{
    /// The model as EF builds it for SQL Server (the one the migration is made from). Nothing connects.
    private static IModel Model()
    {
        var options = new DbContextOptionsBuilder<ServisyoDbContext>()
            .UseSqlServer("Server=(localdb)\\MSSQLLocalDB;Database=SERVISYO_MODEL_ONLY;Trusted_Connection=True")
            .Options;
        using var db = new ServisyoDbContext(options);
        return db.GetService<IDesignTimeModel>().Model;
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "sql", "DatabaseDesign-v2.sql"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!.FullName;
    }

    private static string Read(params string[] parts) => File.ReadAllText(Path.Combine(new[] { RepoRoot() }.Concat(parts).ToArray()));

    /// The plain text of a migration step: EXEC(N'...') without the wrapper, quotes single again, \n line ends.
    private static string Unwrap(string sql)
    {
        var s = sql.Replace("\r\n", "\n").Trim();
        return s["EXEC(N'".Length..^"')".Length].Replace("''", "'").TrimEnd();
    }

    private static int GoAfter(string design, int start) =>
        start + System.Text.RegularExpressions.Regex.Match(design[start..], @"(?m)^GO[ \t]*$").Index;

    // ================================================================== the model

    [Fact]
    public void Services_HaveOneNamePerProviderPerCategory()
    {
        var entity = Model().FindEntityType(typeof(Service))!;
        var index = Assert.Single(entity.GetIndexes(), i => i.GetDatabaseName() == ServisyoDbContext.ServiceNameIndex);
        Assert.True(index.IsUnique);
        Assert.Null(index.GetFilter());
        Assert.Equal(new[] { "PROVIDER_ID", "CATEGORY_ID", "SERVICE_NAME" }, index.Properties.Select(p => p.GetColumnName()));
        Assert.Equal("UX_SERVICES_PROVIDER_CATEGORY_NAME", ServisyoDbContext.ServiceNameIndex);
    }

    [Fact]
    public void ARequest_KeepsTheRequestedBusinessDetails_AllOrNone()
    {
        var entity = Model().FindEntityType(typeof(ProviderNameChangeRequest))!;
        string Type(string property) => entity.FindProperty(property)!.GetColumnType();
        Assert.Equal("nvarchar(155)", Type(nameof(ProviderNameChangeRequest.BusinessName)));
        Assert.Equal("nvarchar(11)", Type(nameof(ProviderNameChangeRequest.PhoneNumber)));
        Assert.Equal("nvarchar(255)", Type(nameof(ProviderNameChangeRequest.Address)));
        Assert.Equal("money", Type(nameof(ProviderNameChangeRequest.BaseFee)));
        Assert.All(new[] { "BusinessName", "PhoneNumber", "Address", "BaseFee" }, p => Assert.True(entity.FindProperty(p)!.IsNullable));
        Assert.Null(entity.FindProperty(nameof(ProviderNameChangeRequest.IsProfileRequest)));          // worked out, not stored

        var check = Assert.Single(entity.GetCheckConstraints(), c => c.Name == ProviderProfileSql.ProfileCheckName);
        Assert.Equal(ServisyoDbContext.NameChangeProfileCheck, check.Sql);
        Assert.StartsWith("([BUSINESS_NAME] IS NULL AND [PHONE_NUMBER] IS NULL AND [ADDRESS] IS NULL AND [BASE_FEE] IS NULL) OR (", check.Sql);
        Assert.Contains("[BASE_FEE] >= 1 AND [BASE_FEE] <= 100000 AND [BASE_FEE] = ROUND([BASE_FEE], 2)", check.Sql);
        Assert.Equal((1, 100000), (BaseFeeRules.Min, BaseFeeRules.Max));                              // the same rule as registration
    }

    // ================================================================== the SQL steps

    [Fact]
    public void TheSteps_ComeInOrder_AndDownPutsBackTheCurrentVersions()
    {
        var names = new[] { "usp_RegisterProvider", "usp_AddService", "usp_GetNotifications" };
        Assert.Equal(3, ProviderProfileSql.CreateAll.Length);
        Assert.Equal(3, ProviderProfileSql.RestoreOld.Length);
        for (var i = 0; i < names.Length; i++)
        {
            Assert.StartsWith("EXEC(N'CREATE OR ALTER PROCEDURE dbo." + names[i], ProviderProfileSql.CreateAll[i]);
            Assert.StartsWith("EXEC(N'CREATE OR ALTER PROCEDURE dbo." + names[i], ProviderProfileSql.RestoreOld[i]);
            Assert.EndsWith("')", ProviderProfileSql.CreateAll[i].TrimEnd());
        }
        Assert.Equal(MoneyColumnsSql.RegisterProvider, ProviderProfileSql.RestoreOld[0]);           // v2.13
        Assert.Equal(MoneyColumnsSql.AddService, ProviderProfileSql.RestoreOld[1]);                 // v2.13
        Assert.Equal(StartWindowSql.GetNotifications212, ProviderProfileSql.RestoreOld[2]);         // v2.12
    }

    [Fact]
    public void RegisterProvider_V214_MiddleNameOptional_BaseFeeFrom1To100000()
    {
        var sql = ProviderProfileSql.RegisterProvider;
        Assert.Contains("SERVISYO-DB-V2 (v2.14: optional middle name, base fee 1 to 100,000) (v2.13: peso amounts are MONEY)", sql);
        Assert.DoesNotContain("Please enter your middle name.", sql);
        Assert.Contains("IF LEN(@MiddleName) < 2 THROW 50102, N''" + InputRules.MiddleNameTooShortMessage + "''", sql);
        Assert.Contains("IF @BaseFee < 1 OR @BaseFee > 100000 THROW 50109, N''Enter a base fee from 1 to 100,000.''", sql);
        Assert.DoesNotContain("1,000,000", sql);
        Assert.Contains("SET @BaseFee = ROUND(@BaseFee, 2);", sql);                                 // v2.13 kept
    }

    [Fact]
    public void AddService_V214_OneNamePerCategory_PriceMoreThan0_AndAtLeastTheBaseFee()
    {
        var sql = ProviderProfileSql.AddService;
        Assert.Contains("SERVISYO-DB-V2 (v2.14: one name per category, price at least the base fee)", sql);
        Assert.Contains("WHERE PROVIDER_ID = @ProviderId AND CATEGORY_ID = @CategoryId", sql);
        Assert.Contains("THROW 50126, N''" + ServiceRules.DuplicateMessage + "''", sql);              // the same words as the website
        Assert.Contains("@Price <= 0", sql);
        Assert.Contains("IF @Price < ISNULL(@BaseFee, 0)", sql);
        Assert.Contains("CONCAT(N''The price must be at least your base fee ('', NCHAR(8369), CONVERT(NVARCHAR(30), @BaseFee, 1), N'').'')", sql);
        Assert.Contains("WHILE CHARINDEX(N''  '', @ServiceName) > 0", sql);
        Assert.DoesNotContain("You already have a service with this name.''", sql);
        Assert.DoesNotContain("Enter a price from 0", sql);
        Assert.Equal("The price must be at least your base fee (₱500.00).", ServiceRules.BelowBaseFee(500m));   // what the procedure writes too
    }

    [Fact]
    public void TheBell_V214_SaysProfileChange_AndKeepsTheNameOnlyTexts()
    {
        var bell = ProviderProfileSql.GetNotifications;
        Assert.Contains("SERVISYO-DB-V2  (v2.14: profile change requests)", bell);
        Assert.Contains("asks to change their profile details. Open Profile Changes to approve or reject it.", bell);
        Assert.Contains("Your profile change request was approved. Your profile now shows the new details.", bell);
        Assert.Contains("Your profile change request was not approved, so your profile stays the same.", bell);
        Assert.Contains("Your name change request was approved. Your name is now ", bell);          // a request sent before v2.14
        Assert.Contains("N''name-change''", bell);
        Assert.Contains("N''name-change-new''", bell);
        Assert.DoesNotContain("Open Name Changes", bell);
        // everything else of v2.12 is still there, line for line
        var changed = new[] { "SERVISYO-DB-V2  (v2.3:", "-- provider: the answer to a name change request (v2.8)",
            "WHEN N''Approved'' THEN CONCAT(N''Your name change request was approved.", "ELSE CONCAT(N''Your name change request (to ''",
            "-- administrator: every name change request that is still Pending (v2.8)", "asks to change their name to ''", "Open Name Changes" };
        foreach (var line in StartWindowSql.GetNotifications212.Split('\n').Select(l => l.TrimEnd('\r')))
            if (!changed.Any(c => line.Contains(c, StringComparison.Ordinal))) Assert.Contains(line, bell);
    }

    // ================================================================== the design file and the tools

    [Fact]
    public void TheDesignFile_IsV214_WithTheSameSql()
    {
        var design = Read("docs", "sql", "DatabaseDesign-v2.sql").Replace("\r\n", "\n");
        Assert.Matches(@"DATABASE DESIGN v2\.\d+", design);                                     // the newest version itself: AdminAccountsTests (v2.15)
        Assert.Contains("WHAT CHANGED IN v2.14 (EF migration \"ProviderProfileRequests\")", design);
        Assert.Matches(@"MigrationId LIKE N'%\[_\]\w+'", design);                               // PART 0: the newest migration itself: AdminAccountsTests
        Assert.Contains("    BUSINESS_NAME                NVARCHAR(155)   NULL,", design);
        Assert.Contains("    PHONE_NUMBER                 NVARCHAR(11)    NULL,", design);
        Assert.Contains("    BASE_FEE                     MONEY           NULL,              -- v2.14", design);
        Assert.Contains("CONSTRAINT " + ProviderProfileSql.ProfileCheckName + " CHECK (" + ServisyoDbContext.NameChangeProfileCheck + ")", design);
        Assert.Contains("CREATE UNIQUE INDEX " + ServisyoDbContext.ServiceNameIndex + " ON SERVICES (PROVIDER_ID, CATEGORY_ID, SERVICE_NAME);", design);
        Assert.DoesNotContain("CREATE INDEX IX_SERVICES_PROVIDER_ID ON SERVICES", design);

        var names = new[] { "usp_RegisterProvider", "usp_AddService", "usp_GetNotifications" };
        for (var i = 0; i < names.Length; i++)
        {
            var start = design.IndexOf("CREATE OR ALTER PROCEDURE dbo." + names[i] + "\n", StringComparison.Ordinal);
            Assert.True(start >= 0, names[i]);
            // v2.16 replaced usp_AddService (ServicePriceSql.AddService, built on this one; ServicePriceLimitTests checks it)
            var current = names[i] == "usp_AddService" ? ServicePriceSql.AddService : ProviderProfileSql.CreateAll[i];
            Assert.Equal(design[start..GoAfter(design, start)].TrimEnd(), Unwrap(current));
            Assert.DoesNotContain(Unwrap(ProviderProfileSql.RestoreOld[i]), design);                 // the old text is gone
        }
        foreach (var n in Enumerable.Range(47, 5))
            Assert.Contains($"SET @t = N'{n} ", design);
        Assert.DoesNotContain(design, ch => ch >= 128);          // the design file stays ASCII (the peso sign is NCHAR(8369))
    }

    [Fact]
    public void TheTools_KnowTheNewMigration()
    {
        var add = Read("tools", "add-provider-profile.ps1");
        Assert.Contains("ProviderProfileSql.CreateAll", add);
        Assert.Contains("ProviderProfileSql.RestoreOld", add);
        foreach (var op in new[] { "AddColumn PROVIDER_NAME_CHANGE_REQUESTS BUSINESS_NAME", "AddColumn PROVIDER_NAME_CHANGE_REQUESTS PHONE_NUMBER",
                                   "AddColumn PROVIDER_NAME_CHANGE_REQUESTS ADDRESS", "AddColumn PROVIDER_NAME_CHANGE_REQUESTS BASE_FEE",
                                   "CreateIndex SERVICES $Index", "AddCheckConstraint PROVIDER_NAME_CHANGE_REQUESTS $Check",
                                   "DropIndex SERVICES IX_SERVICES_PROVIDER_ID" })
            Assert.Contains(op, add);
        Assert.Contains("$Index = \"" + ServisyoDbContext.ServiceNameIndex + "\"", add);
        Assert.Contains("$Check = \"" + ProviderProfileSql.ProfileCheckName + "\"", add);
        Assert.Contains("MigrationId LIKE N'%[_]MoneyColumns'", add);                                // v2.13 must be there first
        Assert.Contains("ROLLBACK TRANSACTION", add);                                                // the live test keeps nothing
        Assert.Contains(ServiceRules.DuplicateMessage, add);

        var deploy = Read("tools", "make-monster-deploy.ps1");
        Assert.Matches(@"\$Latest = ""\w+""", deploy);                                            // the newest step itself: AdminAccountsTests (v2.15)
        Assert.Contains("THROW 50004", deploy);
        var check = Read("docs", "sql", "check-monster-before-deploy.sql");
        Assert.Contains("MigrationId LIKE N'%[_]ProviderProfileRequests'", check);
        Assert.Contains("GROUP BY s.PROVIDER_ID, s.CATEGORY_ID, s.SERVICE_NAME", check);
    }

    // ================================================================== Change Password (provider My Profile)

    private static async Task<(ProviderProfileService Svc, ServisyoDbContext Db, Provider Mary, PasswordHasher<User> Hasher)> WorldAsync(
        string approval = ApprovalStatuses.Approved)
    {
        var db = new ServisyoDbContext(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        var hasher = new PasswordHasher<User>();
        var user = new User
        {
            FirstName = "Mary", LastName = "Reyes", Email = $"{Guid.NewGuid():N}@test.com", Role = Roles.ServiceProvider,
            AccountStatus = AccountStatuses.Active
        };
        user.PasswordHash = hasher.HashPassword(user, "OldPass123");
        var mary = new Provider { BusinessName = "Mary Plumbing", ApprovalStatus = approval, User = user };
        db.Providers.Add(mary);
        await db.SaveChangesAsync();
        return (new ProviderProfileService(db, null, hasher), db, mary, hasher);
    }

    private static ProviderPasswordForm Pw(string? current = "OldPass123", string? next = "NewPass456", string? confirm = "NewPass456") =>
        new() { CurrentPassword = current, NewPassword = next, ConfirmPassword = confirm };

    [Fact]
    public async Task ChangePassword_WithTheRightCurrentPassword_SavesOnlyANewHash()
    {
        var (svc, db, mary, hasher) = await WorldAsync();
        var oldHash = mary.User.PasswordHash;

        var result = await svc.ChangePasswordAsync(mary.UserId, Pw());

        Assert.True(result.Saved);
        Assert.Equal(PasswordChangeMessages.Changed, result.Message);
        var user = await db.Users.AsNoTracking().SingleAsync();
        Assert.NotEqual(oldHash, user.PasswordHash);
        Assert.DoesNotContain("NewPass456", user.PasswordHash);
        Assert.NotEqual(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, user.PasswordHash, "NewPass456"));
        Assert.Equal(PasswordVerificationResult.Failed, hasher.VerifyHashedPassword(user, user.PasswordHash, "OldPass123"));
    }

    [Theory]
    [InlineData("", "NewPass456", "NewPass456", "CurrentPassword", PasswordChangeMessages.CurrentMissing)]
    [InlineData("Wrong1234", "NewPass456", "NewPass456", "CurrentPassword", PasswordChangeMessages.CurrentWrong)]
    [InlineData("OldPass123", "Short1", "Short1", "NewPassword", "The password must be at least 8 characters.")]
    [InlineData("OldPass123", "lettersonly", "lettersonly", "NewPassword", "Password must contain at least one letter and one number.")]
    [InlineData("OldPass123", "12345678", "12345678", "NewPassword", "Password must contain at least one letter and one number.")]
    [InlineData("OldPass123", "OldPass123", "OldPass123", "NewPassword", PasswordChangeMessages.SameAsCurrent)]
    [InlineData("OldPass123", "NewPass456", "NewPass457", "ConfirmPassword", PasswordChangeMessages.NoMatch)]
    public async Task ChangePassword_ARule_IsBroken_NothingIsSaved(string current, string next, string confirm, string field, string message)
    {
        var (svc, db, mary, _) = await WorldAsync();
        var oldHash = mary.User.PasswordHash;

        var result = await svc.ChangePasswordAsync(mary.UserId, Pw(current, next, confirm));

        Assert.False(result.Saved);
        Assert.Equal(message, result.FieldErrors[field]);
        Assert.Equal(oldHash, (await db.Users.AsNoTracking().SingleAsync()).PasswordHash);
    }

    [Theory]
    [InlineData(ApprovalStatuses.Pending, ProviderDashboardAccess.Pending)]
    [InlineData(ApprovalStatuses.Rejected, ProviderDashboardAccess.Rejected)]
    public async Task ChangePassword_OnlyOnTheApprovedProvidersPage(string approval, ProviderDashboardAccess access)
    {
        var (svc, db, mary, _) = await WorldAsync(approval);
        var oldHash = mary.User.PasswordHash;

        var result = await svc.ChangePasswordAsync(mary.UserId, Pw());

        Assert.Equal(access, result.Access);
        Assert.False(result.Saved);
        Assert.Equal(oldHash, (await db.Users.AsNoTracking().SingleAsync()).PasswordHash);
        Assert.Equal(ProviderDashboardAccess.NotAllowed, (await svc.ChangePasswordAsync(999, Pw())).Access);
    }

    [Fact]
    public void ThePasswordCard_HasAnEyeOnEachOfTheThreeBoxes()
    {
        var view = Read("src", "Servisyo.Web", "Views", "ProviderProfile", "Index.cshtml");
        foreach (var box in new[] { "pf-pw-current", "pf-pw-new", "pf-pw-confirm" })
        {
            Assert.Contains($"id=\"{box}\"", view);
            Assert.Contains($"<partial name=\"_PasswordToggle\" model=\"@(\"{box}\")\" />", view);
        }
        Assert.Contains("asp-action=\"ChangePassword\"", view);
        Assert.Contains("name=\"CurrentPassword\" type=\"password\"", view);
        Assert.Contains("Request Profile Change", view);
        Assert.Contains("Middle Name <span class=\"sv-fld__opt\">(optional)</span>", view);
        Assert.Contains("data-sv-pw-form", Read("src", "Servisyo.Web", "wwwroot", "js", "provider-profile.js"));
        Assert.Contains("password-toggle.js", Read("src", "Servisyo.Web", "Views", "Shared", "_PortalLayout.cshtml"));
    }
}
