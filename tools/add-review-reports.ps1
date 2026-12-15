# SERVISYO database v2.17 ("ReviewReports"): a provider can report a review.
#   - REVIEWS gets FLAG_REASON NVARCHAR(500) NULL (why) and FLAGGED_AT DATETIME2 NULL (when), with the CHECK
#     CK_REVIEWS_FLAG: a report is all or nothing (a reason that is not blank AND its moment, or neither).
#   - The website: "Report this review" on the provider's My Profile; the review becomes Flagged (out of the rating until
#     an administrator keeps or hides it) and Admin > Reviews > Flagged shows the reason.
#   - Website only (no database change): the Summary report's Bookings by Status donut.
#
# Run from the repo root:   powershell -ExecutionPolicy Bypass -File tools\add-review-reports.ps1
#
# What it does, stopping at the FIRST problem (SERVISYO is not changed until you type YES):
#   0. a read-only look at SERVISYO (v2.16 first; the new names are free; reviews already Flagged)
#   1. build + run all tests
#   2. create the EF migration "ReviewReports" and check it holds exactly the 2 columns and the CHECK - nothing else
#   3. BACKUP of SERVISYO to Documents\SERVISYO-backups (COPY_ONLY)
#   4. only if you type YES: update SERVISYO, then check it, and a live test inside a transaction that is always
#      ROLLED BACK (nothing is kept)
# Safe to run again: anything already done is skipped. Nothing in your data is changed by this script.
$ErrorActionPreference = "Stop"
$Server = "(localdb)\MSSQLLocalDB"
$Main = "SERVISYO"
$Web = "src\Servisyo.Web"
$MigDir = "$Web\Migrations"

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

# ---------------------------------------------------------------- 0. the files from the zip must be here, v2.16 first
if (-not (Test-Path "$Web\Services\ReviewReportService.cs")) { Stop-Here "$Web\Services\ReviewReportService.cs is missing - extract the zip in the repo root first." }
$v216 = Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]ServicePriceLimit'"
if ($v216 -ne 1) { Stop-Here "$Main is not on database v2.16 yet. Run tools\add-service-price-limit.ps1 first." }
function Find-Migration { Get-ChildItem $MigDir -Filter "*_ReviewReports.cs" | Where-Object { $_.Name -notlike "*.Designer.cs" } | Sort-Object Name | Select-Object -Last 1 }

Say "0. A look at $Main (read-only)"
$applied0 = (Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]ReviewReports'") -eq 1
if (-not $applied0) {
    $taken = (Invoke-Sql $Main @"
SELECT N'column REVIEWS.' + c.name AS TAKEN FROM sys.columns c WHERE c.object_id = OBJECT_ID(N'dbo.REVIEWS') AND c.name IN (N'FLAG_REASON', N'FLAGGED_AT')
UNION ALL
SELECT N'object ' + o.name FROM sys.objects o WHERE o.name = N'CK_REVIEWS_FLAG';
"@).Tables[0]
    if ($taken.Rows.Count -gt 0) {
        $taken | Format-Table -AutoSize | Out-Host
        Stop-Here "these names are already used in $Main, but the ReviewReports migration is not applied - send the table above to Claude."
    }
}
$flagged = Scalar $Main "SELECT COUNT(*) FROM dbo.REVIEWS WHERE STATUS = N'Flagged'"
if ($flagged -gt 0) { Write-Host "Note: $flagged review(s) are already Flagged. They stay as they are, with no reason (only new reports have one)." -ForegroundColor Yellow }
else { Write-Host "No review is Flagged at the moment." -ForegroundColor Green }

# ---------------------------------------------------------------- 1. build + tests
Say "1. Build and tests"
dotnet build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed - send the errors above to Claude." }
dotnet test --no-build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "some tests failed - send the result above to Claude." }

# ---------------------------------------------------------------- 2. the migration
Say "2. The EF migration ReviewReports"
$mig = Find-Migration
if (-not $mig) {
    Ef @("migrations", "add", "ReviewReports")
    $mig = Find-Migration
    if (-not $mig) { Stop-Here "dotnet ef did not create the ReviewReports migration - send the text above to Claude." }
}
$m = [System.IO.File]::ReadAllText($mig.FullName)
$upSig = "protected override void Up(MigrationBuilder migrationBuilder)"
$downSig = "protected override void Down(MigrationBuilder migrationBuilder)"
$up = $m.IndexOf($upSig); $down = $m.IndexOf($downSig)
if ($up -lt 0 -or $down -lt 0) { Stop-Here "unexpected migration file $($mig.Name) - send it to Claude." }
$upPart = $m.Substring($up, $down - $up)

# exactly: 2 x AddColumn on REVIEWS (FLAG_REASON, FLAGGED_AT) and 1 x AddCheckConstraint CK_REVIEWS_FLAG
$ops = @()
foreach ($op in ([regex]::Split($upPart, 'migrationBuilder\.') | Select-Object -Skip 1)) { $ops += ([regex]::Match($op, '^\w+')).Value }
$okOps = ($ops.Count -eq 3) -and (($ops | Where-Object { $_ -eq "AddColumn" }).Count -eq 2) -and (($ops | Where-Object { $_ -eq "AddCheckConstraint" }).Count -eq 1)
$okNames = $upPart.Contains('"FLAG_REASON"') -and $upPart.Contains('"FLAGGED_AT"') -and $upPart.Contains('"CK_REVIEWS_FLAG"') -and $upPart.Contains('table: "REVIEWS"')
if (-not ($okOps -and $okNames)) {
    Write-Host "EF operations in Up(): $($ops -join ', ')" -ForegroundColor Red
    Stop-Here "the migration $($mig.Name) is not exactly the 2 REVIEWS columns and CK_REVIEWS_FLAG - send that file to Claude. (To undo it: dotnet ef migrations remove --project $Web)"
}
$migId = [System.IO.Path]::GetFileNameWithoutExtension($mig.Name)
Write-Host "OK: $migId adds REVIEWS.FLAG_REASON, REVIEWS.FLAGGED_AT and CK_REVIEWS_FLAG - nothing else." -ForegroundColor Green

$applied = (Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'$(Q $migId)'") -eq 1
if ($applied) { Write-Host "Already applied to $Main." }
else {
    # ------------------------------------------------------------ 3. backup
    Say "3. Backup of $Main"
    $backupDir = Join-Path $env:USERPROFILE "Documents\SERVISYO-backups"
    New-Item -ItemType Directory -Force $backupDir | Out-Null
    $bak = Join-Path $backupDir ("SERVISYO-before-v2.17-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".bak")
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
    (SELECT COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
     WHERE c.object_id = OBJECT_ID(N'dbo.REVIEWS') AND c.name = N'FLAG_REASON' AND t.name = N'nvarchar' AND c.max_length = 1000 AND c.is_nullable = 1) AS FLAG_REASON_OK,
    (SELECT COUNT(*) FROM sys.columns c JOIN sys.types t ON t.user_type_id = c.user_type_id
     WHERE c.object_id = OBJECT_ID(N'dbo.REVIEWS') AND c.name = N'FLAGGED_AT' AND t.name = N'datetime2' AND c.is_nullable = 1) AS FLAGGED_AT_OK,
    (SELECT COUNT(*) FROM sys.check_constraints WHERE name = N'CK_REVIEWS_FLAG' AND parent_object_id = OBJECT_ID(N'dbo.REVIEWS') AND is_not_trusted = 0) AS CHECK_TRUSTED
"@).Tables[0]
$result | Format-Table -AutoSize | Out-Host
$row = $result.Rows[0]
if ($row.MIGRATION_APPLIED -ne 1 -or $row.FLAG_REASON_OK -ne 1 -or $row.FLAGGED_AT_OK -ne 1 -or $row.CHECK_TRUSTED -ne 1) {
    Write-Host "Something is not as expected - send the table above to Claude." -ForegroundColor Red
    exit 1
}

# a live test on your own data, inside a transaction that is always rolled back (nothing is kept):
#   1. a visible review is reported the way the website does it: Flagged + reason + moment
#      -> the provider's REVIEW_COUNT goes down by one (trg_Reviews_RatingSync) and SYSTEM_LOGS has the status line
#   2. a report without its moment is refused by CK_REVIEWS_FLAG (547)
Say "Live test (rolled back, nothing is kept)"
$live = (Invoke-Sql $Main @"
SET NOCOUNT ON;
DECLARE @rev INT, @prov INT, @before INT, @after INT, @logged INT, @report NVARCHAR(400) = NULL, @check NVARCHAR(400) = NULL;
SELECT TOP (1) @rev = r.REVIEW_ID, @prov = b.PROVIDER_ID
FROM dbo.REVIEWS r JOIN dbo.BOOKINGS b ON b.BOOKING_ID = r.BOOKING_ID
WHERE r.STATUS = N'Visible' AND r.FLAGGED_AT IS NULL
ORDER BY r.REVIEW_ID;
IF @rev IS NOT NULL
BEGIN
    BEGIN TRY
        BEGIN TRANSACTION;
        SET @before = (SELECT REVIEW_COUNT FROM dbo.SERVICE_PROVIDERS WHERE PROVIDER_ID = @prov);
        UPDATE dbo.REVIEWS SET STATUS = N'Flagged', FLAG_REASON = N'Live test v2.17', FLAGGED_AT = SYSUTCDATETIME() WHERE REVIEW_ID = @rev;
        SET @after = (SELECT REVIEW_COUNT FROM dbo.SERVICE_PROVIDERS WHERE PROVIDER_ID = @prov);
        SET @logged = (SELECT COUNT(*) FROM dbo.SYSTEM_LOGS WHERE ENTITY_NAME = N'Review' AND ENTITY_ID = @rev AND ACTION_TYPE = N'UPDATE'
                       AND DESCRIPTION LIKE N'%status ''Visible'' -> ''Flagged''%');
        SET @report = CASE WHEN @after = @before - 1 AND @logged >= 1 THEN N'FLAGGED' ELSE CONCAT(N'count ', @before, N' -> ', @after, N', log lines ', @logged) END;
    END TRY
    BEGIN CATCH SET @report = CONCAT(ERROR_NUMBER(), N': ', ERROR_MESSAGE()); END CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    BEGIN TRY
        BEGIN TRANSACTION;
        UPDATE dbo.REVIEWS SET FLAG_REASON = N'Live test v2.17', FLAGGED_AT = NULL WHERE REVIEW_ID = @rev;
        SET @check = N'ACCEPTED';
    END TRY
    BEGIN CATCH SET @check = CAST(ERROR_NUMBER() AS NVARCHAR(20)); END CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
END
SELECT @report AS REPORT, @check AS REASON_WITHOUT_DATE;
"@).Tables[0]
$live | Format-List | Out-Host
$l = $live.Rows[0]
$bad = $false
if ($l.REPORT -is [DBNull]) { Write-Host "(live test skipped: no visible review in $Main yet)" }
else {
    if ("$($l.REPORT)" -ne "FLAGGED") { $bad = $true }
    if ("$($l.REASON_WITHOUT_DATE)" -ne "547") { $bad = $true }
}
if ($bad) {
    Write-Host "The live test did not give the expected result - send the text above to Claude. (It was rolled back: nothing was kept.)" -ForegroundColor Red
    exit 1
}
Write-Host ""
Write-Host "DONE: $Main is on database v2.17 - providers can report a review." -ForegroundColor Green
Write-Host "Next: dotnet run --project $Web, then as a provider: My Profile > Reviews > Report this review; as an administrator: Reviews > Flagged (the reason is shown); and Export PDF Report > Summary (the donut)."
