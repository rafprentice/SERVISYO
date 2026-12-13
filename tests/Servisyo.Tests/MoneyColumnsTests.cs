using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Servisyo.Web.Data;
using Servisyo.Web.Models;
using Xunit;

namespace Servisyo.Tests;

/// Database v2.13 ("MoneyColumns"): every peso amount is MONEY. The real check is tools\add-money-columns.ps1 (it
/// changes your SERVISYO and tests it inside a transaction that is rolled back); these tests make sure the model and
/// the SQL steps are what the migration needs.
public class MoneyColumnsTests
{
    /// The model as EF builds it for SQL Server (the one the migration is made from). Nothing connects: the
    /// connection string is never opened. (The in-memory database cannot say a column's SQL type.)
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

    [Theory]
    [InlineData(typeof(Service), nameof(Service.Price), "PRICE")]
    [InlineData(typeof(BookingService), nameof(BookingService.PriceSnapshot), "PRICE_SNAPSHOT")]
    [InlineData(typeof(Booking), nameof(Booking.TotalFee), "TOTAL_FEE")]
    [InlineData(typeof(Provider), nameof(Provider.BaseFee), "BASE_FEE")]
    public void EveryPesoAmount_IsMoney(Type entity, string property, string column)
    {
        var p = Model().FindEntityType(entity)!.FindProperty(property)!;
        Assert.Equal(column, p.GetColumnName());
        Assert.Equal("money", p.GetColumnType());
    }

    [Fact]
    public void NoDecimalColumn_IsLeft_ExceptTheRating()
    {
        var decimals = Model().GetEntityTypes()
            .SelectMany(e => e.GetProperties())
            .Where(p => p.ClrType == typeof(decimal) || p.ClrType == typeof(decimal?))
            .Where(p => p.GetColumnType() != "money")
            .Select(p => $"{p.DeclaringType.ClrType.Name}.{p.Name} {p.GetColumnType()}")
            .ToList();
        Assert.Equal(new[] { "Provider.AvgRating decimal(2,1)" }, decimals);   // a rating 0.0-5.0, not money
    }

    [Theory]
    [InlineData(typeof(Service), "CK_SERVICES_PRICE", ServisyoDbContext.ServicePriceCheck)]
    [InlineData(typeof(BookingService), "CK_BOOKING_SERVICES_PRICE", ServisyoDbContext.BookingServicePriceCheck)]
    [InlineData(typeof(Booking), "CK_BOOKINGS_FEE", ServisyoDbContext.BookingFeeCheck)]
    [InlineData(typeof(Provider), "CK_PROVIDERS_COUNTS", ServisyoDbContext.ProviderCountsCheck)]
    public void EveryPesoAmount_IsChecked_NotNegative_AndCentavosOnly(Type entity, string name, string sql)
    {
        var check = Assert.Single(Model().FindEntityType(entity)!.GetCheckConstraints(), c => c.Name == name);
        Assert.Equal(sql, check.Sql);
        Assert.Contains(">= 0", sql);
        Assert.Matches(@"\[(\w+)\] = ROUND\(\[\1\], 2\)", sql);
    }

    [Fact]
    public void TheReviewCountRule_IsKept()
    {
        Assert.StartsWith("[REVIEW_COUNT] >= 0 AND ", ServisyoDbContext.ProviderCountsCheck);
        Assert.Contains("[BASE_FEE] IS NULL OR", ServisyoDbContext.ProviderCountsCheck);   // a provider without a base fee
    }

    /// Where the GO line after an object starts (the end of the object's text in the design file).
    private static int GoAfter(string design, int start) =>
        start + System.Text.RegularExpressions.Regex.Match(design[start..], @"(?m)^GO[ \t]*$").Index;

    [Fact]
    public void TheTools_KnowTheNewMigration()
    {
        var root = RepoRoot();
        var add = File.ReadAllText(Path.Combine(root, "tools", "add-money-columns.ps1"));
        Assert.Contains("MoneyColumnsSql.CreateAll", add);
        Assert.Contains("MoneyColumnsSql.RestoreOld", add);
        Assert.Contains("MoneyColumnsSql.RefreshAfterDown", add);
        foreach (var op in new[] { "AlterColumn SERVICES PRICE", "AlterColumn BOOKING_SERVICES PRICE_SNAPSHOT",
                                   "AlterColumn BOOKINGS TOTAL_FEE", "AlterColumn SERVICE_PROVIDERS BASE_FEE",
                                   "AddCheckConstraint BOOKING_SERVICES CK_BOOKING_SERVICES_PRICE" })
            Assert.Contains(op, add);
        Assert.Contains("MigrationId LIKE N'%[_]StartWindow'", add);                  // v2.12 must be there first
        Assert.Contains("ROLLBACK TRANSACTION", add);                                 // the live test keeps nothing
        Assert.Contains("m.is_schema_bound = 1", add);                                // CHECKs are not reported as blockers
        var deploy = File.ReadAllText(Path.Combine(root, "tools", "make-monster-deploy.ps1"));
        Assert.Matches(@"\$Latest = ""\w+""", deploy);   // the newest step itself: ProviderProfileRequestTests (v2.14)
        var check = File.ReadAllText(Path.Combine(root, "docs", "sql", "check-monster-before-deploy.sql"));
        Assert.Contains("MigrationId LIKE N'%[_]MoneyColumns'", check);
        Assert.Contains("m.is_schema_bound = 1", check);
    }

    /// Running the design file once saved its PART 1 table list (a comment) as part of fn_DayOfWeek, because no GO
    /// came between them. Now one does; and add-money-columns.ps1 saves such a function again without the comment,
    /// and compares the amounts BEFORE the checks (so a failing check cannot skip the comparison).
    [Fact]
    public void TheTableList_IsNotSavedWithTheFirstFunction()
    {
        var root = RepoRoot();
        var design = File.ReadAllText(Path.Combine(root, "docs", "sql", "DatabaseDesign-v2.sql")).Replace("\r\n", "\n");
        var list = design.IndexOf("PART 1 - TABLES (REFERENCE ONLY - NOT EXECUTED)", StringComparison.Ordinal);
        var first = design.IndexOf("CREATE OR ALTER ", list, StringComparison.Ordinal);
        Assert.True(list > 0 && first > list);
        Assert.Matches(@"(?m)^GO[ \t]*$", design[list..first]);

        var add = File.ReadAllText(Path.Combine(root, "tools", "add-money-columns.ps1"));
        Assert.Contains("PART 1 - TABLES (REFERENCE ONLY - NOT EXECUTED)", add);
        Assert.True(add.IndexOf("Every amount is the same as before", StringComparison.Ordinal)
                    < add.IndexOf("AS PESO_DECIMALS_LEFT", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ the SQL steps

    private static readonly string[] Procedures =
        { "usp_RegisterProvider", "usp_AddService", "usp_CreateBooking", "usp_ApproveAndPay", "usp_GetMonthlyReport" };

    [Fact]
    public void TheFiveProcedures_ComeInOrder_WithNoPesoDecimalLeft()
    {
        Assert.Equal(6, MoneyColumnsSql.CreateAll.Length);
        Assert.Equal(5, MoneyColumnsSql.RestoreOld.Length);
        for (var i = 0; i < Procedures.Length; i++)
        {
            var start = "EXEC(N'CREATE OR ALTER PROCEDURE dbo." + Procedures[i];
            Assert.StartsWith(start, MoneyColumnsSql.CreateAll[i]);
            Assert.StartsWith(start, MoneyColumnsSql.RestoreOld[i]);
            Assert.EndsWith("')", MoneyColumnsSql.CreateAll[i].TrimEnd());
            foreach (var d in MoneyColumnsSql.MoneyDecimals) Assert.DoesNotContain(d, MoneyColumnsSql.CreateAll[i]);
            Assert.Contains("MONEY", MoneyColumnsSql.CreateAll[i]);
            Assert.Contains("SERVISYO-DB-V2 (v2.13: peso amounts are MONEY)", MoneyColumnsSql.CreateAll[i]);
            Assert.Contains(MoneyColumnsSql.MoneyDecimals, d => MoneyColumnsSql.RestoreOld[i].Contains(d));
        }
        Assert.Equal(MoneyColumnsSql.RefreshModules, MoneyColumnsSql.CreateAll[5]);
        Assert.Equal(new[] { MoneyColumnsSql.RefreshModules }, MoneyColumnsSql.RefreshAfterDown);
    }

    [Fact]
    public void OnlyTheMoneyTypes_Change_PlusTheTwoRoundingLines()
    {
        static string[] Lines(string s) => s.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < Procedures.Length; i++)
        {
            var old = Lines(MoneyColumnsSql.RestoreOld[i]);
            var now = Lines(MoneyColumnsSql.CreateAll[i]);
            static bool Rounding(string l) => l.Contains("ROUND(@BaseFee, 2)") || l.Contains("ROUND(@Price, 2)");
            Assert.DoesNotContain(old, Rounding);
            Assert.Equal(Procedures[i] is "usp_RegisterProvider" or "usp_AddService" ? 1 : 0, now.Count(Rounding));
            var rest = now.Where(l => !Rounding(l)).ToArray();
            Assert.Equal(old.Length, rest.Length);
            var markerDone = false;
            for (var k = 0; k < old.Length; k++)
            {
                var expected = old[k];
                foreach (var d in MoneyColumnsSql.MoneyDecimals) expected = expected.Replace(d, "MONEY");
                if (!markerDone && expected.Contains("SERVISYO-DB-V2"))
                {
                    var at = expected.IndexOf("SERVISYO-DB-V2", StringComparison.Ordinal) + "SERVISYO-DB-V2".Length;
                    expected = expected.Insert(at, " (v2.13: peso amounts are MONEY)");
                    markerDone = true;
                }
                Assert.Equal(expected, rest[k]);
            }
            Assert.True(markerDone);
        }
    }

    [Fact]
    public void TheRatingAndThePercentages_StayDecimal()
    {
        var report = MoneyColumnsSql.CreateAll[4];
        Assert.Contains("@PlatformFeePercent DECIMAL(5,2)", report);
        Assert.Contains("@Revenue MONEY", report);
        Assert.Contains("@Fees MONEY", report);
    }

    [Fact]
    public void TheRefresh_SkipsSchemaBoundObjects_AndRunsAsOneBatch()
    {
        Assert.StartsWith("EXEC(N'DECLARE @name", MoneyColumnsSql.RefreshModules);
        Assert.Contains("sys.sp_refreshsqlmodule", MoneyColumnsSql.RefreshModules);
        Assert.Contains("''IsSchemaBound'') = 0", MoneyColumnsSql.RefreshModules);
        Assert.Contains("DEALLOCATE modules;')", MoneyColumnsSql.RefreshModules);
    }

    /// The design file has the five procedures exactly as the migrations install them (the migration only wraps them in
    /// EXEC): the v2.13 text, or for usp_RegisterProvider the v2.14 text built on it (ProviderProfileSql), and for
    /// usp_AddService the v2.16 text built on the v2.14 one (ServicePriceSql).
    [Fact]
    public void TheNewTexts_AreTheOnesInTheDesignFile()
    {
        var design = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "sql", "DatabaseDesign-v2.sql")).Replace("\r\n", "\n");
        var latest = new[] { ProviderProfileSql.RegisterProvider, ServicePriceSql.AddService,
                             MoneyColumnsSql.CreateAll[2], MoneyColumnsSql.CreateAll[3], MoneyColumnsSql.CreateAll[4] };
        Assert.Equal(MoneyColumnsSql.CreateAll[0], ProviderProfileSql.RestoreOld[0]);      // v2.14 starts from the v2.13 texts
        Assert.Equal(MoneyColumnsSql.CreateAll[1], ProviderProfileSql.RestoreOld[1]);
        for (var i = 0; i < Procedures.Length; i++)
        {
            var start = design.IndexOf("CREATE OR ALTER PROCEDURE dbo." + Procedures[i] + "\n", StringComparison.Ordinal);
            Assert.True(start >= 0, Procedures[i]);
            var expected = design[start..GoAfter(design, start)].TrimEnd();

            var now = latest[i].Replace("\r\n", "\n").Trim();
            now = now["EXEC(N'".Length..^"')".Length].Replace("''", "'").TrimEnd();
            Assert.Equal(expected, now);
            Assert.Contains("(v2.13: peso amounts are MONEY)", now);

            var old = MoneyColumnsSql.RestoreOld[i].Replace("\r\n", "\n").Trim();
            old = old["EXEC(N'".Length..^"')".Length].Replace("''", "'").TrimEnd();
            Assert.DoesNotContain(old, design);                                       // the v2.12 text is gone
        }
    }

    /// No procedure, function, view or trigger of the design file keeps a peso DECIMAL any more.
    [Fact]
    public void NoObject_HasAPesoDecimal()
    {
        var design = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "sql", "DatabaseDesign-v2.sql")).Replace("\r\n", "\n");
        var objects = System.Text.RegularExpressions.Regex.Matches(design,
            @"(?m)^CREATE OR ALTER (?:PROCEDURE|FUNCTION|TRIGGER|VIEW) dbo\.(\w+)");
        Assert.True(objects.Count > 40);                                              // the whole file was read
        var withDecimal = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in objects)
        {
            var body = design[m.Index..GoAfter(design, m.Index)];
            if (MoneyColumnsSql.MoneyDecimals.Any(d => body.Contains(d, StringComparison.OrdinalIgnoreCase))) withDecimal.Add(m.Groups[1].Value);
        }
        Assert.Empty(withDecimal);
    }

    /// The design file has v2.13: the four columns are MONEY with their CHECKs (the same text as the EF model), and
    /// self-test 46 checks it on the real database.
    [Fact]
    public void TheDesignFile_HasV213()
    {
        var design = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "sql", "DatabaseDesign-v2.sql")).Replace("\r\n", "\n");
        Assert.Matches(@"DATABASE DESIGN v2\.\d+", design);   // the newest version itself: ProviderProfileRequestTests (v2.14)
        Assert.Contains("WHAT CHANGED IN v2.13 (EF migration \"MoneyColumns\")", design);
        Assert.Matches(@"MigrationId LIKE N'%\[_\]\w+'", design);   // PART 0: the newest migration itself: ProviderProfileRequestTests
        Assert.Contains("    BASE_FEE                     MONEY           NULL,", design);
        Assert.Contains("    PRICE                        MONEY           NOT NULL,", design);
        Assert.Contains("    TOTAL_FEE                    MONEY           NOT NULL,", design);
        Assert.Contains("    PRICE_SNAPSHOT               MONEY           NOT NULL,", design);
        Assert.Contains("    AVG_RATING                   DECIMAL(2,1)", design);           // a rating stays DECIMAL
        Assert.Contains("CONSTRAINT CK_SERVICES_PRICE CHECK (" + ServisyoDbContext.ServicePriceCheck + ")", design);
        Assert.Contains("CONSTRAINT CK_BOOKING_SERVICES_PRICE CHECK (" + ServisyoDbContext.BookingServicePriceCheck + ")", design);
        Assert.Contains("CONSTRAINT CK_BOOKINGS_FEE CHECK (" + ServisyoDbContext.BookingFeeCheck + ")", design);
        Assert.Contains("CONSTRAINT CK_PROVIDERS_COUNTS CHECK (" + ServisyoDbContext.ProviderCountsCheck + ")", design);
        Assert.Contains("PRICE MONEY, DURATION_MINUTES INT,", design);                // the self-test's search table
        Assert.Contains("SET @t = N'46 Every peso amount is MONEY", design);
        Assert.Contains("@Price = 850.505", design);
        Assert.Contains("@BaseFee = 1500.555", design);
    }
}
