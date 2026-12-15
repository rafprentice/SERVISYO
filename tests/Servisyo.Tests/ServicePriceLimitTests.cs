using Microsoft.EntityFrameworkCore;
using Servisyo.Web.Data;
using Servisyo.Web.Models;
using Servisyo.Web.Services;
using Servisyo.Web.ViewModels;
using Xunit;

namespace Servisyo.Tests;

/// Database v2.16 (EF migration "ServicePriceLimit"): a service price is at most 100,000 PHP - the website (Add New
/// Service, Edit Service, the boxes that cannot hold more) and usp_AddService say the same. The real procedure runs in
/// SQL Server in self-tests 54 - 55 of docs/sql/DatabaseDesign-v2.sql and in tools/add-service-price-limit.ps1.
public class ServicePriceLimitTests
{
    private static string RepoFile(params string[] parts)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "docs", "sql", "DatabaseDesign-v2.sql"))) dir = dir.Parent;
        Assert.NotNull(dir);
        return Path.Combine(new[] { dir!.FullName }.Concat(parts).ToArray());
    }

    private static string Read(params string[] parts) => File.ReadAllText(RepoFile(parts)).Replace("\r\n", "\n");

    private static string Unwrap(string sql)
    {
        var s = sql.Replace("\r\n", "\n").Trim();
        Assert.StartsWith("EXEC(N'", s);
        return s["EXEC(N'".Length..^"')".Length].Replace("''", "'").TrimEnd();
    }

    private static int GoAfter(string design, int start) => design.IndexOf("\nGO\n", start, StringComparison.Ordinal);

    private static (ProviderOfferingsService svc, ServisyoDbContext db) Create()
    {
        var db = new ServisyoDbContext(new DbContextOptionsBuilder<ServisyoDbContext>().UseInMemoryDatabase(Guid.NewGuid().ToString()).Options);
        return (new ProviderOfferingsService(db), db);
    }

    private static async Task<(Provider provider, ServiceCategory category)> SetupAsync(ServisyoDbContext db, decimal? baseFee = 500m)
    {
        var p = new Provider
        {
            BusinessName = "Marco's Plumbing Works", ApprovalStatus = ApprovalStatuses.Approved, BaseFee = baseFee,
            User = new User { FirstName = "Marco", LastName = "Reyes", Email = $"{Guid.NewGuid():N}@test.com", PasswordHash = "x",
                              Role = Roles.ServiceProvider, AccountStatus = AccountStatuses.Active }
        };
        var c = new ServiceCategory { CategoryName = "Plumbing", IsActive = true };
        db.Providers.Add(p);
        db.ServiceCategories.Add(c);
        await db.SaveChangesAsync();
        return (p, c);
    }

    // ---------------------------------------------------------------- the rule
    [Fact]
    public void TheMaximum_Is100000_TheSameAsTheHighestBaseFee()
    {
        Assert.Equal(100_000m, ServiceRules.MaxPrice);
        Assert.Equal(ServiceRules.MaxPrice, ProviderOfferingsService.MaxPrice);
        Assert.Equal((decimal)BaseFeeRules.Max, ServiceRules.MaxPrice);
        Assert.Equal("The price can be at most ₱100,000.00.", ServiceRules.PriceTooHigh);
    }

    [Theory]
    [InlineData(100000, true)]
    [InlineData(99999.99, true)]
    [InlineData(100000.01, false)]
    [InlineData(99999999, false)]
    [InlineData(100000000, false)]
    public async Task Add_AcceptsUpTo100000(decimal price, bool ok)
    {
        var (svc, db) = Create();
        var (p, c) = await SetupAsync(db);
        var r = await svc.AddAsync(p.UserId, new AddServiceForm { ServiceName = "Pipe Repair", CategoryId = c.CategoryId, Price = price, DurationMinutes = 60 });
        Assert.Equal(ok, r.Added);
        if (!ok) Assert.Equal(ServiceRules.PriceTooHigh, r.FieldErrors["Price"]);
        Assert.Equal(ok ? 1 : 0, await db.Services.CountAsync());
    }

    [Fact]
    public async Task Edit_RefusesAPriceAbove100000()
    {
        var (svc, db) = Create();
        var (p, c) = await SetupAsync(db);
        Assert.True((await svc.AddAsync(p.UserId, new AddServiceForm { ServiceName = "Pipe Repair", CategoryId = c.CategoryId, Price = 800m, DurationMinutes = 60 })).Added);
        var s = await db.Services.SingleAsync();

        var tooHigh = await svc.UpdateAsync(p.UserId, s.ServiceId, new EditServiceForm { ServiceName = "Pipe Repair", CategoryId = c.CategoryId, Price = 150_000m });
        Assert.False(tooHigh.Succeeded);
        Assert.Equal(ServiceRules.PriceTooHigh, tooHigh.FieldErrors["Price"]);
        Assert.Equal(800m, (await db.Services.SingleAsync()).Price);

        var top = await svc.UpdateAsync(p.UserId, s.ServiceId, new EditServiceForm { ServiceName = "Pipe Repair", CategoryId = c.CategoryId, Price = 100_000m });
        Assert.True(top.Succeeded);
        Assert.Equal(100_000m, (await db.Services.SingleAsync()).Price);
    }

    // ---------------------------------------------------------------- the boxes cannot hold more
    [Fact]
    public void ThePriceAndBaseFeeBoxes_CannotHoldMoreThan100000()
    {
        var page = Read("src", "Servisyo.Web", "Views", "ProviderServices", "Index.cshtml");
        Assert.DoesNotContain("99999999.99", page);
        Assert.Equal(2, page.Split("max=\"@maxPrice\"").Length - 1);                 // Add New Service and Edit Service
        Assert.Contains("data-sv-price-cap=\"sv-svc-price-max\"", page);
        Assert.Contains("data-sv-price-cap=\"sv-edit-price-max\"", page);
        Assert.Contains("up to ₱100,000.", page);

        var js = Read("src", "Servisyo.Web", "wwwroot", "js", "provider-services.js");
        Assert.Contains("input[data-sv-price-cap]", js);
        Assert.Contains("box.value = good;", js);                                     // typing past the max is undone
        // opening or closing Edit Service clears the old errors: the two notes are hidden then, never removed
        Assert.Equal(2, page.Split("role=\"alert\" data-sv-cap-note hidden>").Length - 1);
        Assert.Contains(".sv-fld__err:not([data-sv-cap-note]), .sv-formerr", js);
        Assert.Contains("form.querySelectorAll(\"[data-sv-cap-note]\").forEach(function (note) { note.hidden = true; });", js);

        var fee = Read("src", "Servisyo.Web", "wwwroot", "js", "base-fee.js");
        Assert.Contains("box.value = good;", fee);
        Assert.Contains("show(box, msg(box, \"max\"));", fee);
    }

    // ---------------------------------------------------------------- the procedure and the design file
    [Fact]
    public void AddService_V216_SaysAtMost100000()
    {
        var sql = ServicePriceSql.AddService;
        Assert.Contains("SERVISYO-DB-V2 (v2.16: price at most 100,000)", sql);
        Assert.Contains("IF @Price IS NULL OR @Price <= 0 OR @Price > 100000", sql);
        Assert.Contains("THROW 50124, N''Enter a price more than 0, up to 100,000.'', 1;", sql);
        Assert.DoesNotContain("99999999.99", sql);
        Assert.DoesNotContain("99,999,999.99", sql);
        Assert.Contains("IF @Price < ISNULL(@BaseFee, 0)", sql);                       // v2.14 rules kept
        Assert.Single(ServicePriceSql.CreateAll);
        Assert.Equal(ServicePriceSql.AddService, ServicePriceSql.CreateAll[0]);
        Assert.Equal(ProviderProfileSql.AddService, ServicePriceSql.RestoreOld.Single());   // Down: the v2.14 text
    }

    [Fact]
    public void TheDesignFile_IsV216_WithTheSameSql()
    {
        var design = Read("docs", "sql", "DatabaseDesign-v2.sql");
        Assert.Matches(@"DATABASE DESIGN v2\.\d+", design);                     // the newest version itself: ReviewReportTests (v2.17)
        Assert.Contains("WHAT CHANGED IN v2.16 (EF migration \"ServicePriceLimit\")", design);
        Assert.Matches(@"MigrationId LIKE N'%\[_\]\w+'", design);               // PART 0: the newest migration itself: ReviewReportTests
        var start = design.IndexOf("CREATE OR ALTER PROCEDURE dbo.usp_AddService\n", StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Equal(design[start..GoAfter(design, start)].TrimEnd(), Unwrap(ServicePriceSql.AddService));
        Assert.DoesNotContain(Unwrap(ProviderProfileSql.AddService), design);
        Assert.Contains("SET @t = N'54 ", design);
        Assert.Contains("SET @t = N'55 ", design);
        Assert.DoesNotContain(design, ch => ch >= 128);                               // the design file stays ASCII
    }

    [Fact]
    public void TheTools_KnowTheNewMigration()
    {
        var add = Read("tools", "add-service-price-limit.ps1");
        Assert.Contains("ServicePriceSql.CreateAll", add);
        Assert.Contains("ServicePriceSql.RestoreOld", add);
        Assert.Contains("[_]AdminAccounts", add);                                    // v2.15 must be in first
        Assert.Contains("ROLLBACK", add);
        Assert.Contains("50124: Enter a price more than 0, up to 100,000.", add);

        var deploy = Read("tools", "make-monster-deploy.ps1");
        Assert.Matches(@"\$Latest = ""\w+""", deploy);                           // the newest step itself: ReviewReportTests (v2.17)
        Assert.Matches(@"Run tools\\add-[a-z-]+\.ps1 first", deploy);

        var check = Read("docs", "sql", "check-monster-before-deploy.sql");
        Assert.Contains("MigrationId LIKE N'%[_]ServicePriceLimit'", check);
    }
}
