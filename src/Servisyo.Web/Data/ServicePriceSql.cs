namespace Servisyo.Web.Data;

/// Database v2.16 (EF migration "ServicePriceLimit"): a service price is at most 100,000 PHP, the same as the highest
/// base fee (BaseFeeRules.Max) and the same as the website (ServiceRules.MaxPrice). It was 99,999,999.99 before.
/// No table or column changes, so EF makes an empty migration; tools\add-service-price-limit.ps1 adds these SQL steps:
///   Up, LAST:    usp_AddService v2.16
///   Down, FIRST: usp_AddService as it was (v2.14)
/// CK_SERVICES_PRICE is not changed: a price saved before v2.16 above 100,000 stays valid until it is changed (the same
/// way v2.14 kept older prices below the base fee). The text is the v2.14 one with a few lines changed, every anchor ONE
/// line that must be found exactly once (otherwise the app does not even start, and a test fails). The plain text is the
/// SAME as docs/sql/DatabaseDesign-v2.sql (a test compares them).
public static class ServicePriceSql
{
    // ------------------------------------------------------------------ usp_AddService (from v2.14)

    public static readonly string AddServiceOld = ProviderProfileSql.AddService;                          // v2.14

    public static readonly string AddService = ReplaceAll(AddServiceOld,
        ("SERVISYO-DB-V2 (v2.14: one name per category, price at least the base fee) (v2.13: peso amounts are MONEY)",
         "SERVISYO-DB-V2 (v2.16: price at most 100,000) (v2.14: one name per category, price at least the base fee) (v2.13: peso amounts are MONEY)"),
        ("       (v2.14), price more than 0 and at least the provider''s base fee (v2.14),",
         "       (v2.14), price more than 0 and at least the provider''s base fee (v2.14), at most 100,000 (v2.16),"),
        ("    IF @Price IS NULL OR @Price <= 0 OR @Price > 99999999.99   -- v2.14: more than 0 (0 was allowed before)",
         "    IF @Price IS NULL OR @Price <= 0 OR @Price > 100000   -- v2.14: more than 0 (0 was allowed before); v2.16: at most 100,000"),
        ("        THROW 50124, N''Enter a price more than 0, up to 99,999,999.99.'', 1;",
         "        THROW 50124, N''Enter a price more than 0, up to 100,000.'', 1;"));

    // ------------------------------------------------------------------ the migration steps

    /// Up, LAST.
    public static readonly string[] CreateAll = { AddService };

    /// Down, FIRST: usp_AddService as it was in v2.14.
    public static readonly string[] RestoreOld = { AddServiceOld };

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
            throw new InvalidOperationException("Database v2.16: a line to change was not found exactly once: " + oldText.Trim());
        return string.Concat(sql.AsSpan(0, at), newText, sql.AsSpan(at + oldText.Length));
    }
}
