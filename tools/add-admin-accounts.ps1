# SERVISYO database v2.15 ("AdminAccounts"): administrators register administrators.
#   - Admin > Users > "+ Register Admin": a signed-in administrator creates another administrator (the public sign-up
#     still makes only customers and service providers). No new table: an administrator is a USERS row.
#   - trg_Users_Audit v2.15: the System Logs line of a new administrator reads
#     "Admin {name} registered a new Admin account: {new name} ({new email})."
#   - Admin > Users > Admins: suspend / reactivate / deactivate ANOTHER administrator (never yourself). ADMIN_ACTIONS keeps
#     it with TARGET_TYPE 'ADMIN' and the new column TARGET_ADMIN_ID (FOREIGN KEY to USERS, index); the two CHECKs allow it
#   - Export PDF Report (Admin Dashboard): Dashboard / Summary / Details for any month (no database change)
#   The SQL step is Servisyo.Web.Data.AdminAccountsSql, added to the migration by this script.
#
# Run from the repo root:   powershell -ExecutionPolicy Bypass -File tools\add-admin-accounts.ps1
#
# What it does, stopping at the FIRST problem (SERVISYO is not changed until you type YES):
#   0. a read-only look at SERVISYO (v2.14 first; the new names are free)
#   1. build + run all tests
#   2. create the EF migration "AdminAccounts", check that EF only adds the column, its FOREIGN KEY and index and
#      changes the two CHECKs, and add the AdminAccountsSql step to it
#   3. BACKUP of SERVISYO to Documents\SERVISYO-backups (COPY_ONLY)
#   4. only if you type YES: update SERVISYO, then check it, and a live test inside a transaction that is always
#      ROLLED BACK (nothing is kept)
# Safe to run again: anything already done is skipped. Nothing in your data is changed by this script.
$ErrorActionPreference = "Stop"
$Server = "(localdb)\MSSQLLocalDB"
$Main = "SERVISYO"
$Web = "src\Servisyo.Web"
$MigDir = "$Web\Migrations"
$Fk = "FK_ADMIN_ACTIONS_USERS_TARGET_ADMIN_ID"
$Index = "IX_ADMIN_ACTIONS_TARGET_ADMIN_ID"

function Conn([string]$db) { "Server=$Server;Database=$db;Trusted_Connection=True;TrustServerCertificate=True" }
function Say([string]$text) { Write-Host ""; Write-Host "== $text" -ForegroundColor Cyan }
function Stop-Here([string]$text) { Write-Host ""; Write-Host "STOPPED: $text" -ForegroundColor Red; Write-Host "Nothing was changed in $Main."; exit 1 }
function Q([string]$s) { $s.Replace("'", "''") }

function Invoke-Sql([string]$db, [string]$sql) {
    $c = New-Object System.Data.SqlClient.SqlConnection (Conn $db)
    $c.Open()
    try {
        $cmd = $c.CreateCommand()
        $cmd.CommandText = $sql
        $cmd.CommandTimeout = 600
        $ds = New-Object System.Data.DataSet
        [void](New-Object System.Data.SqlClient.SqlDataAdapter $cmd).Fill($ds)
        return $ds
    } finally { $c.Close() }
}
function Scalar([string]$db, [string]$sql) { (Invoke-Sql $db $sql).Tables[0].Rows[0][0] }

function Ef([string[]]$efArgs) {
    & dotnet ef @efArgs --project $Web | Out-Host
    if ($LASTEXITCODE -ne 0) { Stop-Here "dotnet ef $($efArgs -join ' ') failed - send the text above to Claude." }
}

# the index of the "}" that closes the block opened by the "{" at $open
function Block-End([string]$text, [int]$open) {
    $depth = 0
    for ($i = $open; $i -lt $text.Length; $i++) {
        if ($text[$i] -eq '{') { $depth++ }
        elseif ($text[$i] -eq '}') { $depth--; if ($depth -eq 0) { return $i } }
    }
    return -1
}

# ---------------------------------------------------------------- 0. the files from the zip must be here, v2.14 first
if (-not (Test-Path "$Web\Data\AdminAccountsSql.cs")) { Stop-Here "$Web\Data\AdminAccountsSql.cs is missing - extract the zip in the repo root first." }
$ctx = [System.IO.File]::ReadAllText((Resolve-Path "$Web\Data\ServisyoDbContext.cs").Path)
if (-not $ctx.Contains("AdminActionTargetTypeCheck") -or -not $ctx.Contains("TargetAdminId")) { Stop-Here "Data\ServisyoDbContext.cs is not the v2.15 one - extract the zip in the repo root first." }
$v214 = Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]ProviderProfileRequests'"
if ($v214 -ne 1) { Stop-Here "$Main is not on database v2.14 yet. Run tools\add-provider-profile.ps1 first." }
function Find-Migration { Get-ChildItem $MigDir -Filter "*_AdminAccounts.cs" | Where-Object { $_.Name -notlike "*.Designer.cs" } | Sort-Object Name | Select-Object -Last 1 }

Say "0. A look at $Main (read-only)"
$admins = (Invoke-Sql $Main @"
SELECT USER_ID, FIRST_NAME, LAST_NAME, EMAIL, ACCOUNT_STATUS FROM dbo.USERS WHERE ROLE = N'Administrator' ORDER BY USER_ID;
"@).Tables[0]
Write-Host "Administrator accounts now: $($admins.Rows.Count)"
$admins | Format-Table -AutoSize | Out-Host
if (($admins.Rows | Where-Object { $_.ACCOUNT_STATUS -eq "Active" }).Count -eq 0) {
    Write-Host "Note: no ACTIVE administrator - nobody could use + Register Admin. The update still works." -ForegroundColor Yellow
}

# the two new names must be free (made by nobody else)
$taken = Scalar $Main @"
SELECT (SELECT COUNT(*) FROM sys.objects WHERE name = N'$Fk' AND parent_object_id <> OBJECT_ID(N'dbo.ADMIN_ACTIONS'))
     + (SELECT COUNT(*) FROM sys.indexes WHERE name = N'$Index' AND object_id <> OBJECT_ID(N'dbo.ADMIN_ACTIONS'))
"@
if ($taken -ne 0) { Stop-Here "a constraint or index named $Fk or $Index already exists on another table - send this line to Claude." }

# ---------------------------------------------------------------- 1. build + tests
Say "1. Build and tests"
dotnet build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed - send the errors above to Claude." }
dotnet test --no-build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "some tests failed - send the result above to Claude." }

# ---------------------------------------------------------------- 2. the migration
Say "2. The EF migration AdminAccounts"
$mig = Find-Migration
if (-not $mig) {
    Ef @("migrations", "add", "AdminAccounts")
    $mig = Find-Migration
    if (-not $mig) { Stop-Here "dotnet ef did not create the AdminAccounts migration - send the text above to Claude." }
}
$m = [System.IO.File]::ReadAllText($mig.FullName)
$upSig = "protected override void Up(MigrationBuilder migrationBuilder)"
$downSig = "protected override void Down(MigrationBuilder migrationBuilder)"
$up = $m.IndexOf($upSig); $down = $m.IndexOf($downSig)
if ($up -lt 0 -or $down -lt 0) { Stop-Here "unexpected migration file $($mig.Name) - send it to Claude." }
$upPart = $m.Substring($up, $down - $up)

# EF must only add the column with its FOREIGN KEY and index and swap the two CHECKs; our Sql step is skipped
$found = @()
Write-Host "EF operations in Up():"
foreach ($op in ([regex]::Split($upPart, 'migrationBuilder\.') | Select-Object -Skip 1)) {
    $name = ([regex]::Match($op, '^\w+')).Value
    if ($name -eq "Sql" -and ($op.Contains("AdminAccountsSql.") -or $op.StartsWith("Sql(sql)"))) { continue }
    $what = ([regex]::Match($op, '\bname: "(\w+)"')).Groups[1].Value
    $t = ([regex]::Match($op, '\btable: "(\w+)"')).Groups[1].Value
    $line = "$name $t $what"
    Write-Host "  $line"
    $found += $line
}
$expected = @(
    "AddColumn ADMIN_ACTIONS TARGET_ADMIN_ID",
    "DropCheckConstraint ADMIN_ACTIONS CK_ADMIN_ACTIONS_TARGET",
    "DropCheckConstraint ADMIN_ACTIONS CK_ADMIN_ACTIONS_TARGET_TYPE",
    "AddCheckConstraint ADMIN_ACTIONS CK_ADMIN_ACTIONS_TARGET",
    "AddCheckConstraint ADMIN_ACTIONS CK_ADMIN_ACTIONS_TARGET_TYPE",
    "CreateIndex ADMIN_ACTIONS $Index",
    "AddForeignKey ADMIN_ACTIONS $Fk")
$missing = @($expected | Where-Object { $_ -notin $found })
$extra = @($found | Where-Object { $_ -notin $expected })
$wrong = @()
if (([regex]::Matches($upPart, 'nullable: true')).Count -ne 1) { $wrong += "nullable: true should appear once (TARGET_ADMIN_ID allows NULL)" }
if (([regex]::Matches($upPart, 'nullable: false')).Count -ne 0) { $wrong += "a new column is NOT NULL (TARGET_ADMIN_ID must allow NULL)" }
if (([regex]::Matches($upPart, 'principalTable: "USERS"')).Count -ne 1) { $wrong += "the FOREIGN KEY should point to USERS" }
if (([regex]::Matches($upPart, 'onDelete: ReferentialAction\.Restrict')).Count -ne 1) { $wrong += "the FOREIGN KEY must never cascade (Restrict)" }
if (-not $upPart.Contains("'ADMIN'")) { $wrong += "the new CHECKs do not mention 'ADMIN'" }
if ($missing.Count -gt 0 -or $extra.Count -gt 0 -or $wrong.Count -gt 0) {
    if ($missing.Count -gt 0) { Write-Host "Missing: $($missing -join '; ')" -ForegroundColor Red }
    if ($extra.Count -gt 0) { Write-Host "Not expected: $($extra -join '; ')" -ForegroundColor Red }
    if ($wrong.Count -gt 0) { Write-Host "Not as expected: $($wrong -join '; ')" -ForegroundColor Red }
    Stop-Here "the migration $($mig.Name) is not only the v2.15 changes - send that file to Claude. (To undo it: dotnet ef migrations remove --project $Web)"
}

if (-not $m.Contains("AdminAccountsSql.CreateAll")) {
    $nl = "`r`n"
    # Up: LAST trg_Users_Audit v2.15 (the line of a new administrator)
    $upOpen = $m.IndexOf("{", $m.IndexOf($upSig))
    $upEnd = Block-End $m $upOpen
    $m = $m.Insert($upEnd, "$nl            // database v2.15: trg_Users_Audit writes ""Admin ... registered a new Admin account: ..."" for a new administrator$nl" +
                           "            foreach (var sql in Servisyo.Web.Data.AdminAccountsSql.CreateAll) migrationBuilder.Sql(sql);$nl        ")
    # Down: FIRST refuse while ADMIN rows exist (the v2.2 CHECKs would not allow them), then the v2.10 trigger
    $downOpen = $m.IndexOf("{", $m.IndexOf($downSig))
    $m = $m.Insert($downOpen + 1, "$nl            // database v2.15 undone: refused while ADMIN_ACTIONS has ADMIN rows; trg_Users_Audit as it was (v2.10)$nl" +
                                  "            foreach (var sql in Servisyo.Web.Data.AdminAccountsSql.RestoreOld) migrationBuilder.Sql(sql);$nl")
    [System.IO.File]::WriteAllText($mig.FullName, $m)
    Write-Host "Added the AdminAccountsSql steps to $($mig.Name)."
    dotnet build | Out-Host
    if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed after adding the SQL steps - send $($mig.Name) to Claude." }
}
$migId = [System.IO.Path]::GetFileNameWithoutExtension($mig.Name)
Write-Host "OK: $migId adds ADMIN_ACTIONS.TARGET_ADMIN_ID (FOREIGN KEY, index), the ADMIN target in the two CHECKs and trg_Users_Audit v2.15." -ForegroundColor Green

$applied = (Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'$(Q $migId)'") -eq 1
if ($applied) { Write-Host "Already applied to $Main." }
else {
    # ------------------------------------------------------------ 3. backup
    Say "3. Backup of $Main"
    $backupDir = Join-Path $env:USERPROFILE "Documents\SERVISYO-backups"
    New-Item -ItemType Directory -Force $backupDir | Out-Null
    $bak = Join-Path $backupDir ("SERVISYO-before-v2.15-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".bak")
    [void](Invoke-Sql "master" "BACKUP DATABASE [$Main] TO DISK = N'$(Q $bak)' WITH COPY_ONLY, INIT, CHECKSUM;")
    Write-Host "Backup: $bak"

    # ------------------------------------------------------------ 4. SERVISYO
    Say "4. Update $Main"
    $answer = Read-Host "Type YES to update $Main now (anything else stops here)"
    if ($answer -cne "YES") { Write-Host "Not updated. Run this script again when you are ready."; exit 0 }
    Ef @("database", "update")
}

# ---------------------------------------------------------------- the checks
$result = (Invoke-Sql $Main @"
SELECT
    (SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'$(Q $migId)') AS MIGRATION_APPLIED,
    (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.ADMIN_ACTIONS') AND name = N'TARGET_ADMIN_ID'
        AND TYPE_NAME(system_type_id) = N'int' AND is_nullable = 1) AS NEW_COLUMN,
    (SELECT COUNT(*) FROM sys.foreign_keys WHERE name = N'$Fk' AND parent_object_id = OBJECT_ID(N'dbo.ADMIN_ACTIONS')
        AND referenced_object_id = OBJECT_ID(N'dbo.USERS') AND delete_referential_action = 0 AND is_disabled = 0 AND is_not_trusted = 0) AS FOREIGN_KEY,
    (SELECT COUNT(*) FROM sys.indexes WHERE name = N'$Index' AND object_id = OBJECT_ID(N'dbo.ADMIN_ACTIONS')) AS TARGET_INDEX,
    (SELECT COUNT(*) FROM sys.check_constraints WHERE parent_object_id = OBJECT_ID(N'dbo.ADMIN_ACTIONS') AND is_disabled = 0 AND is_not_trusted = 0
        AND ((name = N'CK_ADMIN_ACTIONS_TARGET_TYPE' AND [definition] LIKE N'%''ADMIN''%')
          OR (name = N'CK_ADMIN_ACTIONS_TARGET' AND [definition] LIKE N'%''ADMIN''%' AND [definition] LIKE N'%TARGET_ADMIN_ID%'))) AS ADMIN_CHECKS,
    (SELECT COUNT(*) FROM sys.sql_modules m JOIN sys.objects o ON o.object_id = m.object_id
     WHERE o.name = N'trg_Users_Audit' AND m.[definition] LIKE N'%(v2.15: a new administrator)%') AS USERS_TRIGGER_V215
"@).Tables[0]
$result | Format-Table -AutoSize | Out-Host
$row = $result.Rows[0]
if ($row.MIGRATION_APPLIED -ne 1 -or $row.NEW_COLUMN -ne 1 -or $row.FOREIGN_KEY -ne 1 -or $row.TARGET_INDEX -ne 1 -or $row.ADMIN_CHECKS -ne 2 -or $row.USERS_TRIGGER_V215 -ne 1) {
    Write-Host "Something is not as expected - send the table above to Claude." -ForegroundColor Red
    exit 1
}

# a live test on your own data, inside ONE transaction that is always rolled back (nothing is kept):
#   1. an active administrator "registers" an administrator (as the website does: SESSION_CONTEXT says who is signed in);
#      the System Logs line is "Admin {name} registered a new Admin account: Live Test (...)."
#   2. an ADMIN_ACTIONS row about that administrator (TARGET_TYPE ADMIN) is accepted
#   3. a mixed-up one (TARGET_TYPE ADMIN without TARGET_ADMIN_ID) is refused by the CHECK (547)
Say "Live test (rolled back, nothing is kept)"
$live = (Invoke-Sql $Main @"
SET NOCOUNT ON;
DECLARE @a INT, @new INT, @email NVARCHAR(256), @line NVARCHAR(500), @want NVARCHAR(500),
        @logLine NVARCHAR(10) = NULL, @adminRow NVARCHAR(400) = NULL, @mixedUp NVARCHAR(400) = NULL;
SET @a = (SELECT TOP (1) USER_ID FROM dbo.USERS WHERE ROLE = N'Administrator' AND ACCOUNT_STATUS = N'Active' ORDER BY USER_ID);
IF @a IS NOT NULL
BEGIN
    SET @email = N'live-test-v215-' + LEFT(REPLACE(CONVERT(NVARCHAR(36), NEWID()), N'-', N''), 12) + N'@servisyo.invalid';
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC sp_set_session_context @key = N'servisyo_user_id', @value = @a;
        EXEC sp_set_session_context @key = N'servisyo_user_role', @value = N'Administrator';
        INSERT INTO dbo.USERS (FIRST_NAME, LAST_NAME, EMAIL, PASSWORD_HASH, ROLE, ACCOUNT_STATUS, CREATED_AT, LAST_ACTIVITY_AT, EMAIL_VERIFICATION_PENDING)
        VALUES (N'Live', N'Test', @email, N'LIVE-TEST-NOT-A-REAL-PASSWORD-HASH-0000', N'Administrator', N'Active', SYSUTCDATETIME(), SYSUTCDATETIME(), 0);
        SET @new = CAST(SCOPE_IDENTITY() AS INT);
        EXEC sp_set_session_context @key = N'servisyo_user_id', @value = NULL;
        EXEC sp_set_session_context @key = N'servisyo_user_role', @value = NULL;

        SET @want = CONCAT(N'Admin ', dbo.fn_GetFullName(@a), N' registered a new Admin account: Live Test (', @email, N').');
        SELECT @line = DESCRIPTION FROM dbo.SYSTEM_LOGS
        WHERE ENTITY_NAME = N'User' AND ENTITY_ID = @new AND ACTION_TYPE = N'INSERT' AND USER_ID = @a AND USER_ROLE = N'Administrator';
        SET @logLine = CASE WHEN @line = @want THEN N'OK' ELSE N'WRONG' END;

        INSERT INTO dbo.ADMIN_ACTIONS (ADMIN_USER_ID, ACTION_TYPE, TARGET_TYPE, TARGET_ADMIN_ID, REASON, CREATED_AT)
        VALUES (@a, N'Account Suspended', N'ADMIN', @new, N'Live test v2.15 (rolled back)', SYSUTCDATETIME());
        SET @adminRow = N'ACCEPTED';

        BEGIN TRY
            INSERT INTO dbo.ADMIN_ACTIONS (ADMIN_USER_ID, ACTION_TYPE, TARGET_TYPE, CREATED_AT)
            VALUES (@a, N'Account Suspended', N'ADMIN', SYSUTCDATETIME());
            SET @mixedUp = N'ACCEPTED';
        END TRY
        BEGIN CATCH SET @mixedUp = CONCAT(ERROR_NUMBER(), N': ', ERROR_MESSAGE()); END CATCH
    END TRY
    BEGIN CATCH SET @adminRow = CONCAT(ERROR_NUMBER(), N': ', ERROR_MESSAGE()); END CATCH
    EXEC sp_set_session_context @key = N'servisyo_user_id', @value = NULL;
    EXEC sp_set_session_context @key = N'servisyo_user_role', @value = NULL;
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
END
SELECT @logLine AS NEW_ADMIN_LOG_LINE, @line AS LOG_TEXT, @adminRow AS ADMIN_TARGET_ROW, @mixedUp AS MIXED_UP_ROW;
"@).Tables[0]
$live | Format-List | Out-Host
$l = $live.Rows[0]
$bad = $false
if ($l.ADMIN_TARGET_ROW -is [DBNull] -and $l.NEW_ADMIN_LOG_LINE -is [DBNull]) { Write-Host "(live test skipped: no active administrator)" }
else {
    if ("$($l.NEW_ADMIN_LOG_LINE)" -ne "OK") { $bad = $true }
    if ("$($l.ADMIN_TARGET_ROW)" -ne "ACCEPTED") { $bad = $true }
    if (-not "$($l.MIXED_UP_ROW)".StartsWith("547:")) { $bad = $true }
}
if ($bad) {
    Write-Host "The live test did not give the expected result - send the text above to Claude. (It was rolled back: nothing was kept.)" -ForegroundColor Red
    exit 1
}
Write-Host ""
Write-Host "DONE: $Main is on database v2.15 - administrators register administrators, the Admins tab and the monthly report types." -ForegroundColor Green
Write-Host "Next: dotnet run --project $Web, sign in as an administrator, open Users > + Register Admin, then Users > Admins and Export PDF Report (Dashboard / Summary / Details)."
