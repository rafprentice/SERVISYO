namespace Servisyo.Web.Data;

/// Database v2.13 (EF migration "MoneyColumns"): every peso amount is MONEY (no DECIMAL any more):
///   SERVICES.PRICE, BOOKING_SERVICES.PRICE_SNAPSHOT, BOOKINGS.TOTAL_FEE and SERVICE_PROVIDERS.BASE_FEE.
/// EF changes the four columns and the CHECKs by itself (ServisyoDbContext: decimal = money; the CHECKs now also say
/// "at most 2 decimals", because MONEY keeps 4 and DECIMAL(10,2) kept 2). tools\add-money-columns.ps1 adds these
/// SQL steps to the generated migration:
///   Up, LAST:    the five procedures that had DECIMAL peso amounts, now MONEY, then RefreshModules
///   Down, FIRST: the five procedures as they were (v2.6, v2.0, v2.7, v2.3, v2.3); Down, LAST: RefreshModules
/// The procedure texts are not copied by hand: they are the CURRENT texts (the same as docs/sql/DatabaseDesign-v2.sql,
/// a test compares them) with only the money types changed, plus one line that rounds a typed amount to centavos
/// (a DECIMAL(12,2) parameter did that by itself; a MONEY parameter keeps 4 decimals).
/// AVG_RATING DECIMAL(2,1), the report's percentages DECIMAL(5,2) / DECIMAL(5,1) are not money and stay DECIMAL.
public static class MoneyColumnsSql
{
    /// The DECIMAL types that held peso amounts. Every one of them becomes MONEY.
    public static readonly IReadOnlyList<string> MoneyDecimals = new[] { "DECIMAL(10,2)", "DECIMAL(12,2)", "DECIMAL(18,2)" };

    // ------------------------------------------------------------------ the procedures as they are now

    public static readonly string RegisterProviderOld = MaxJobsSql.RegisterProvider20;                     // v2.6
    public static readonly string AddServiceOld = Find(DatabaseV2Sql.CreateAll, "usp_AddService");          // v2.0
    public static readonly string CreateBookingOld = DayOffRequestsSql.CreateBooking27;                     // v2.7
    public static readonly string ApproveAndPayOld = Find(DerivedDataSql.CreateAll, "usp_ApproveAndPay");   // v2.3
    public static readonly string MonthlyReportOld = Find(DerivedDataSql.CreateAll, "usp_GetMonthlyReport"); // v2.3

    // ------------------------------------------------------------------ v2.13: the same with MONEY

    /// The base fee is rounded to centavos first, as the old DECIMAL(12,2) parameter did (1500.555 -> 1500.56).
    public static readonly string RegisterProvider = ToMoney(ReplaceOnce(RegisterProviderOld,
        "    IF @BaseFee IS NULL THROW 50109,",
        "    SET @BaseFee = ROUND(@BaseFee, 2);   -- v2.13: MONEY keeps 4 decimals, a peso amount has 2\n    IF @BaseFee IS NULL THROW 50109,"));

    /// The price is rounded to centavos first, as the old DECIMAL(12,2) parameter did (850.505 -> 850.51).
    public static readonly string AddService = ToMoney(ReplaceOnce(AddServiceOld,
        "    IF @Price IS NULL OR @Price < 0 OR @Price > 99999999.99",
        "    SET @Price = ROUND(@Price, 2);   -- v2.13: MONEY keeps 4 decimals, a peso amount has 2\n    IF @Price IS NULL OR @Price < 0 OR @Price > 99999999.99"));

    public static readonly string CreateBooking = ToMoney(CreateBookingOld);
    public static readonly string ApproveAndPay = ToMoney(ApproveAndPayOld);
    public static readonly string MonthlyReport = ToMoney(MonthlyReportOld);

    /// Views and table functions remember the types of the columns they show (vw_BookingOverview shows TOTAL_FEE):
    /// after a column changes type, the ones that read the four tables are refreshed, so SSMS and the app see MONEY.
    /// Schema-bound objects (fn_DayOfWeek, fn_AuditValue) read no money column and are skipped.
    public const string RefreshModules = @"EXEC(N'DECLARE @name NVARCHAR(600);
DECLARE modules CURSOR LOCAL FAST_FORWARD FOR
    SELECT QUOTENAME(SCHEMA_NAME(o.schema_id)) + N''.'' + QUOTENAME(o.name)
    FROM sys.objects o
    WHERE o.type IN (''V'', ''IF'', ''TF'') AND o.is_ms_shipped = 0
      AND OBJECTPROPERTY(o.object_id, ''IsSchemaBound'') = 0
      AND EXISTS (SELECT 1 FROM sys.sql_expression_dependencies d
                  WHERE d.referencing_id = o.object_id
                    AND d.referenced_id IN (OBJECT_ID(N''dbo.SERVICES''), OBJECT_ID(N''dbo.BOOKING_SERVICES''),
                                            OBJECT_ID(N''dbo.BOOKINGS''), OBJECT_ID(N''dbo.SERVICE_PROVIDERS'')));
OPEN modules;
FETCH NEXT FROM modules INTO @name;
WHILE @@FETCH_STATUS = 0
BEGIN
    EXEC sys.sp_refreshsqlmodule @name;
    FETCH NEXT FROM modules INTO @name;
END
CLOSE modules;
DEALLOCATE modules;')";

    // ------------------------------------------------------------------ the migration steps

    /// Up, LAST (after EF changed the columns and the CHECKs).
    public static readonly string[] CreateAll =
        { RegisterProvider, AddService, CreateBooking, ApproveAndPay, MonthlyReport, RefreshModules };

    /// Down, FIRST: the five procedures as they were before v2.13.
    public static readonly string[] RestoreOld =
        { RegisterProviderOld, AddServiceOld, CreateBookingOld, ApproveAndPayOld, MonthlyReportOld };

    /// Down, LAST (after EF changed the columns back to DECIMAL(10,2)).
    public static readonly string[] RefreshAfterDown = { RefreshModules };

    // ------------------------------------------------------------------ helpers

    /// Every DECIMAL peso type becomes MONEY; the first SERVISYO-DB-V2 marker says v2.13. Throws when the text has
    /// no peso DECIMAL at all (then it is not the procedure this was written for).
    public static string ToMoney(string sql)
    {
        if (!MoneyDecimals.Any(d => sql.Contains(d, StringComparison.Ordinal)))
            throw new InvalidOperationException("Database v2.13: no DECIMAL peso amount found in " + Name(sql));
        foreach (var d in MoneyDecimals) sql = sql.Replace(d, "MONEY", StringComparison.Ordinal);
        const string marker = "SERVISYO-DB-V2";
        var at = sql.IndexOf(marker, StringComparison.Ordinal);
        if (at < 0) throw new InvalidOperationException("Database v2.13: no SERVISYO-DB-V2 marker in " + Name(sql));
        return sql.Insert(at + marker.Length, " (v2.13: peso amounts are MONEY)");
    }

    private static string Name(string sql) => sql.Length > 60 ? sql[..60] : sql;

    private static string Find(IEnumerable<string> list, string procedure)
    {
        var start = "EXEC(N'CREATE OR ALTER PROCEDURE dbo." + procedure;
        var found = list.Where(s => s.StartsWith(start + "\n", StringComparison.Ordinal)
                                 || s.StartsWith(start + "\r\n", StringComparison.Ordinal)
                                 || s.StartsWith(start + " ", StringComparison.Ordinal)).ToList();
        if (found.Count != 1)
            throw new InvalidOperationException("Database v2.13: the current version was not found exactly once: " + procedure);
        return found[0];
    }

    /// Every anchor is ONE line: a Windows checkout may have \r\n.
    private static string ReplaceOnce(string sql, string oldText, string newText)
    {
        var at = sql.IndexOf(oldText, StringComparison.Ordinal);
        if (at < 0 || sql.IndexOf(oldText, at + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("Database v2.13: a line to change was not found exactly once: " + oldText.Trim());
        return string.Concat(sql.AsSpan(0, at), newText, sql.AsSpan(at + oldText.Length));
    }
}
