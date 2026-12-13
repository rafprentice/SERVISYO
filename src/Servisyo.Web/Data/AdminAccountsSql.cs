namespace Servisyo.Web.Data;

/// Database v2.15 (EF migration "AdminAccounts"): administrators register administrators.
///   - Admin > Users > "+ Register Admin": a signed-in administrator creates another administrator (a USERS row,
///     ROLE Administrator). trg_Users_Audit v2.15 writes its System Logs line in the requested words:
///     "Admin {CurrentAdminName} registered a new Admin account: {NewAdminName} ({NewAdminEmail})."
///     Every other new account keeps the v2.10 standard line "{actor} created User #N: {role} account {email}."
///   - ADMIN_ACTIONS gets a fifth target, ADMIN (TARGET_ADMIN_ID -> USERS), for Admin > Users > Admins. EF adds the
///     column, its FOREIGN KEY and index and changes the two CHECKs by itself (ServisyoDbContext).
/// tools\add-admin-accounts.ps1 adds these SQL steps to the generated migration:
///   Up, LAST:    trg_Users_Audit v2.15
///   Down, FIRST: refuse while ADMIN rows exist (the v2.2 CHECKs would not allow them), then trg_Users_Audit as in v2.10
/// The new text is not copied by hand: it is the v2.10 trigger with two lines changed, every anchor ONE line that must be
/// found exactly once (otherwise the app does not even start, and a test fails). The plain text is the SAME as
/// docs/sql/DatabaseDesign-v2.sql (a test compares them).
public static class AdminAccountsSql
{
    // ------------------------------------------------------------------ trg_Users_Audit (from v2.10)

    public const string UsersAuditOld = AuditStandardSql.UsersAudit;                                      // v2.10

    /// The INSERT line of a new administrator, when the signed-in user (SESSION_CONTEXT) is an administrator, uses the
    /// requested words; the actor's name comes from dbo.fn_GetFullName, the new one from the inserted row.
    public static readonly string UsersAudit = ReplaceOnce(ReplaceOnce(UsersAuditOld,
        "    /* SERVISYO-DB-V2 (v2.10: the standard SYSTEM_LOGS format, one line per changed field)",
        "    /* SERVISYO-DB-V2 (v2.15: a new administrator) (v2.10: the standard SYSTEM_LOGS format, one line per changed field)"),
        "               LEFT(CONCAT(@actor, N' created User #', i.USER_ID, N': ', i.ROLE, N' account ', i.EMAIL, N'.'), 500), @now",
        "               LEFT(CASE WHEN i.ROLE = N'Administrator' AND @role = N'Administrator' AND @uid IS NOT NULL\n" +
        "                         -- v2.15: an administrator registered another administrator (Admin > Users > + Register Admin)\n" +
        "                         THEN CONCAT(N'Admin ', dbo.fn_GetFullName(@uid), N' registered a new Admin account: ',\n" +
        "                                     CONCAT(i.FIRST_NAME, N' ' + NULLIF(i.MIDDLE_NAME, N''), N' ', i.LAST_NAME), N' (', i.EMAIL, N').')\n" +
        "                         ELSE CONCAT(@actor, N' created User #', i.USER_ID, N': ', i.ROLE, N' account ', i.EMAIL, N'.') END, 500), @now");

    // ------------------------------------------------------------------ the migration steps

    /// Down, FIRST: undoing v2.15 is refused while admin-account rows exist (the v2.2 CHECKs do not allow ADMIN).
    public const string DownGuard = @"EXEC(N'IF EXISTS (SELECT 1 FROM dbo.ADMIN_ACTIONS WHERE TARGET_TYPE = N''ADMIN'')
    THROW 50199, N''Database v2.15 cannot be undone while ADMIN_ACTIONS has rows about administrator accounts (TARGET_TYPE ADMIN). Nothing was changed.'', 1;')";

    /// Up, LAST (after EF added the column and changed the CHECKs).
    public static readonly string[] CreateAll = { AuditStandardSql.Exec(UsersAudit) };

    /// Down, FIRST (before EF puts the v2.2 CHECKs back).
    public static readonly string[] RestoreOld = { DownGuard, AuditStandardSql.Exec(UsersAuditOld) };

    /// Every anchor is ONE line: a Windows checkout may have \r\n.
    private static string ReplaceOnce(string sql, string oldText, string newText)
    {
        var at = sql.IndexOf(oldText, StringComparison.Ordinal);
        if (at < 0 || sql.IndexOf(oldText, at + 1, StringComparison.Ordinal) >= 0)
            throw new InvalidOperationException("Database v2.15: a line to change was not found exactly once: " + oldText.Trim());
        return string.Concat(sql.AsSpan(0, at), newText, sql.AsSpan(at + oldText.Length));
    }
}
