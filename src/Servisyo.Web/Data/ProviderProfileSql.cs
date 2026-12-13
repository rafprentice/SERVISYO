namespace Servisyo.Web.Data;

/// Database v2.14 (EF migration "ProviderProfileRequests"): four provider improvements.
///   1. Registration: the middle name is optional; a base fee is 1 to 100,000 PHP (never 0 or below).
///   2. Services: one name per provider PER CATEGORY (UNIQUE index UX_SERVICES_PROVIDER_CATEGORY_NAME), and a price is
///      more than 0 and at least the provider's base fee.
///   3. A name change request became a PROFILE change request: PROVIDER_NAME_CHANGE_REQUESTS also keeps the requested
///      BUSINESS_NAME, PHONE_NUMBER, ADDRESS and BASE_FEE (CHECK CK_PROVIDER_NAME_CHANGE_REQUESTS_PROFILE).
///   4. Change Password on the provider's My Profile (no database change: trg_Users_Audit already writes
///      "... updated User #N: password changed.").
/// EF adds the four columns, the CHECK and the UNIQUE index by itself; tools\add-provider-profile.ps1 adds these SQL
/// steps to the generated migration:
///   Up, LAST:    usp_RegisterProvider, usp_AddService and usp_GetNotifications v2.14
///   Down, FIRST: the same three as they were (v2.13, v2.13, v2.12)
/// The texts are not copied by hand: each is the current version with a few lines changed, every anchor ONE line that
/// must be found exactly once (otherwise the app does not even start, and a test fails). The plain texts are the SAME
/// as docs/sql/DatabaseDesign-v2.sql (a test compares them).
public static class ProviderProfileSql
{
    public const string ProfileCheckName = "CK_PROVIDER_NAME_CHANGE_REQUESTS_PROFILE";

    // ------------------------------------------------------------------ usp_RegisterProvider (from v2.13)

    public static readonly string RegisterProviderOld = MoneyColumnsSql.RegisterProvider;                 // v2.13

    /// The middle name is optional (when given: at least 2 characters, no numbers), and the base fee is 1 to 100,000
    /// PHP, the same as the website (AuthService, BaseFeeRules).
    public static readonly string RegisterProvider = ReplaceOnce(ReplaceOnce(ReplaceOnce(RegisterProviderOld,
        "SERVISYO-DB-V2 (v2.13: peso amounts are MONEY)",
        "SERVISYO-DB-V2 (v2.14: optional middle name, base fee 1 to 100,000) (v2.13: peso amounts are MONEY)"),
        "    IF @MiddleName IS NULL THROW 50102, N''Please enter your middle name.'', 1;",
        "    IF LEN(@MiddleName) < 2 THROW 50102, N''Middle name must be at least 2 characters.'', 1;   -- v2.14: optional; when given, 2 or more letters"),
        "    IF @BaseFee < 0 OR @BaseFee > 1000000 THROW 50109, N''Enter a base fee from 0 to 1,000,000.'', 1;",
        "    IF @BaseFee < 1 OR @BaseFee > 100000 THROW 50109, N''Enter a base fee from 1 to 100,000.'', 1;   -- v2.14: more than 0, as on the website");

    // ------------------------------------------------------------------ usp_AddService (from v2.13)

    public static readonly string AddServiceOld = MoneyColumnsSql.AddService;                             // v2.13

    /// The same name may be used again in ANOTHER category; the price is more than 0 and at least the base fee.
    public static readonly string AddService = ReplaceAll(AddServiceOld,
        ("SERVISYO-DB-V2 (v2.13: peso amounts are MONEY)",
         "SERVISYO-DB-V2 (v2.14: one name per category, price at least the base fee) (v2.13: peso amounts are MONEY)"),
        ("       Same rules as the website: name 1-100 characters and not used twice by the same provider, price 0 or more",
         "       Same rules as the website: name 1-100 characters and not used twice by the same provider in the same category\n" +
         "       (v2.14), price more than 0 and at least the provider''s base fee (v2.14),"),
        ("    SET @ServiceName = NULLIF(LTRIM(RTRIM(@ServiceName)), N'''');",
         "    SET @ServiceName = NULLIF(LTRIM(RTRIM(@ServiceName)), N'''');\n" +
         "    WHILE CHARINDEX(N''  '', @ServiceName) > 0 SET @ServiceName = REPLACE(@ServiceName, N''  '', N'' '');   -- v2.14: inner spaces count once"),
        ("        THROW 50121, N''Only an active, approved service provider can add services.'', 1;",
         "        THROW 50121, N''Only an active, approved service provider can add services.'', 1;\n" +
         "    DECLARE @BaseFee MONEY = (SELECT BASE_FEE FROM dbo.SERVICE_PROVIDERS WHERE PROVIDER_ID = @ProviderId);   -- v2.14: the lowest price"),
        ("    IF @Price IS NULL OR @Price < 0 OR @Price > 99999999.99",
         "    IF @Price IS NULL OR @Price <= 0 OR @Price > 99999999.99   -- v2.14: more than 0 (0 was allowed before)"),
        ("        THROW 50124, N''Enter a price from 0 to 99,999,999.99.'', 1;",
         "        THROW 50124, N''Enter a price more than 0, up to 99,999,999.99.'', 1;\n" +
         "    IF @Price < ISNULL(@BaseFee, 0)   -- v2.14: never below the provider''s base fee\n" +
         "    BEGIN\n" +
         "        DECLARE @PriceMessage NVARCHAR(200) = CONCAT(N''The price must be at least your base fee ('', NCHAR(8369), CONVERT(NVARCHAR(30), @BaseFee, 1), N'').'');\n" +
         "        THROW 50124, @PriceMessage, 1;\n" +
         "    END"),
        ("                   WHERE PROVIDER_ID = @ProviderId AND LOWER(SERVICE_NAME) = LOWER(@ServiceName))",
         "                   WHERE PROVIDER_ID = @ProviderId AND CATEGORY_ID = @CategoryId   -- v2.14: one name per category\n" +
         "                     AND LOWER(SERVICE_NAME) = LOWER(@ServiceName))"),
        ("            THROW 50126, N''You already have a service with this name.'', 1;",
         "            THROW 50126, N''You already have a service with this name under this category.'', 1;"));

    // ------------------------------------------------------------------ usp_GetNotifications (from v2.12)

    public static readonly string GetNotificationsOld = StartWindowSql.GetNotifications212;               // v2.12

    /// The requested name: "Juan Santos" or "Juan Reyes Santos" (the same expression as NameChangeRequestsSql).
    private const string NewName =
        "CONCAT(n.FIRST_NAME, CASE WHEN n.MIDDLE_NAME IS NULL THEN N'''' ELSE N'' '' + n.MIDDLE_NAME END, N'' '', n.LAST_NAME)";

    /// A request with BUSINESS_NAME is a v2.14 profile change request; without it, a name-only request from before.
    public static readonly string GetNotifications = ReplaceAll(GetNotificationsOld,
        ("    /* SERVISYO-DB-V2  (v2.3: replaces the NOTIFICATIONS table",
         "    /* SERVISYO-DB-V2  (v2.14: profile change requests) (v2.3: replaces the NOTIFICATIONS table"),
        ("        -- provider: the answer to a name change request (v2.8)",
         "        -- provider: the answer to a name change request (v2.8); a profile change request (v2.14)"),
        ("                    WHEN N''Approved'' THEN CONCAT(N''Your name change request was approved. Your name is now '', " + NewName + ", N''.'')",
         "                    WHEN N''Approved'' THEN CASE WHEN n.BUSINESS_NAME IS NULL   -- a name-only request (before v2.14)\n" +
         "                         THEN CONCAT(N''Your name change request was approved. Your name is now '', " + NewName + ", N''.'')\n" +
         "                         ELSE N''Your profile change request was approved. Your profile now shows the new details.'' END"),
        ("                    ELSE CONCAT(N''Your name change request (to '', " + NewName + ", N'') was not approved, so your name stays the same.'')",
         "                    ELSE CASE WHEN n.BUSINESS_NAME IS NULL\n" +
         "                         THEN CONCAT(N''Your name change request (to '', " + NewName + ", N'') was not approved, so your name stays the same.'')\n" +
         "                         ELSE N''Your profile change request was not approved, so your profile stays the same.'' END"),
        ("        -- administrator: every name change request that is still Pending (v2.8)",
         "        -- administrator: every name change request that is still Pending (v2.8); a profile change request (v2.14)"),
        ("               CONCAT(pu.FIRST_NAME, N'' '', pu.LAST_NAME, N'' ('', sp.BUSINESS_NAME, N'') asks to change their name to '',",
         "               CASE WHEN n.BUSINESS_NAME IS NOT NULL\n" +
         "                    THEN CONCAT(pu.FIRST_NAME, N'' '', pu.LAST_NAME, N'' ('', sp.BUSINESS_NAME, N'') asks to change their profile details. Open Profile Changes to approve or reject it.'')\n" +
         "                    ELSE CONCAT(pu.FIRST_NAME, N'' '', pu.LAST_NAME, N'' ('', sp.BUSINESS_NAME, N'') asks to change their name to '',"),
        ("                      " + NewName + ", N''. Open Name Changes to approve or reject it.''),",
         "                      " + NewName + ", N''. Open Profile Changes to approve or reject it.'') END,"));

    // ------------------------------------------------------------------ the migration steps

    /// Up, LAST (after EF added the columns, the CHECK and the index).
    public static readonly string[] CreateAll = { RegisterProvider, AddService, GetNotifications };

    /// Down, FIRST (before EF removes the columns the v2.14 bell reads): the three as they were before v2.14.
    public static readonly string[] RestoreOld = { RegisterProviderOld, AddServiceOld, GetNotificationsOld };

    // ------------------------------------------------------------------ helpers

    private static string ReplaceAll(string sql, params (string Old, string New)[] changes)
    {
        foreach (var (oldText, newText) in changes) sql = ReplaceOnce(sql, oldText, newText);
        return sql;
    }

    /// Every anchor is ONE line: a Windows checkout may have \r\n.
    private static string ReplaceOnce(string sql, string oldText, string newText)
    {
        var at = sql.IndexOf(oldText, StringComparison.Ordinal);
        if (at < 0 || sql.IndexOf(oldText, at + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("Database v2.14: a line to change was not found exactly once: " + oldText.Trim());
        return string.Concat(sql.AsSpan(0, at), newText, sql.AsSpan(at + oldText.Length));
    }
}
