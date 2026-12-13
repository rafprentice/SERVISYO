# SERVISYO database v2.16 ("ServicePriceLimit"): a service price is at most 100,000 PHP.
#   - usp_AddService v2.16: a price is more than 0, at least the provider's base fee and at most 100,000 (was
#     99,999,999.99), the same as the website. No table or column changes: the EF migration is empty; this script adds
#     the procedure to it (Servisyo.Web.Data.ServicePriceSql). Prices saved earlier above 100,000 stay until changed.
#   - Website only (no database change): the monthly report's "All" type, a middle initial in an administrator's full
#     name, and price / base fee boxes that cannot hold more than 100,000.
#
# Run from the repo root:   powershell -ExecutionPolicy Bypass -File tools\add-service-price-limit.ps1
#
# What it does, stopping at the FIRST problem (SERVISYO is not changed until you type YES):
#   0. a read-only look at SERVISYO (v2.15 first; how many services are priced above 100,000)
#   1. build + run all tests
#   2. create the EF migration "ServicePriceLimit", check that EF changes nothing by itself, and add the procedure to it
#   3. BACKUP of SERVISYO to Documents\SERVISYO-backups (COPY_ONLY)
#   4. only if you type YES: update SERVISYO, then check it, and a live test inside transactions that are always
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

# the index of the "}" that closes the block opened by the "{" at $open
function Block-End([string]$text, [int]$open) {
    $depth = 0
    for ($i = $open; $i -lt $text.Length; $i++) {
        if ($text[$i] -eq '{') { $depth++ }
        elseif ($text[$i] -eq '}') { $depth--; if ($depth -eq 0) { return $i } }
    }
    return -1
}

# ---------------------------------------------------------------- 0. the files from the zip must be here, v2.15 first
if (-not (Test-Path "$Web\Data\ServicePriceSql.cs")) { Stop-Here "$Web\Data\ServicePriceSql.cs is missing - extract the zip in the repo root first." }
$v215 = Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]AdminAccounts'"
if ($v215 -ne 1) { Stop-Here "$Main is not on database v2.15 yet. Run tools\add-admin-accounts.ps1 first." }
function Find-Migration { Get-ChildItem $MigDir -Filter "*_ServicePriceLimit.cs" | Where-Object { $_.Name -notlike "*.Designer.cs" } | Sort-Object Name | Select-Object -Last 1 }

Say "0. A look at $Main (read-only)"
$high = (Invoke-Sql $Main @"
SELECT s.SERVICE_ID, s.SERVICE_NAME, sp.BUSINESS_NAME, s.PRICE, s.IS_ACTIVE
FROM dbo.SERVICES s JOIN dbo.SERVICE_PROVIDERS sp ON sp.PROVIDER_ID = s.PROVIDER_ID
WHERE s.PRICE > 100000
ORDER BY s.PRICE DESC, s.SERVICE_ID;
"@).Tables[0]
if ($high.Rows.Count -gt 0) {
    $high | Format-Table -AutoSize | Out-Host
    Write-Host "Note: the $($high.Rows.Count) service(s) above are priced over 100,000. They keep their price; when the provider edits one, the new price must be 100,000 or less." -ForegroundColor Yellow
}
else { Write-Host "No service is priced over 100,000." -ForegroundColor Green }

# ---------------------------------------------------------------- 1. build + tests
Say "1. Build and tests"
dotnet build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed - send the errors above to Claude." }
dotnet test --no-build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "some tests failed - send the result above to Claude." }

# ---------------------------------------------------------------- 2. the migration
Say "2. The EF migration ServicePriceLimit"
$mig = Find-Migration
if (-not $mig) {
    Ef @("migrations", "add", "ServicePriceLimit")
    $mig = Find-Migration
    if (-not $mig) { Stop-Here "dotnet ef did not create the ServicePriceLimit migration - send the text above to Claude." }
}
$m = [System.IO.File]::ReadAllText($mig.FullName)
$upSig = "protected override void Up(MigrationBuilder migrationBuilder)"
$downSig = "protected override void Down(MigrationBuilder migrationBuilder)"
$up = $m.IndexOf($upSig); $down = $m.IndexOf($downSig)
if ($up -lt 0 -or $down -lt 0) { Stop-Here "unexpected migration file $($mig.Name) - send it to Claude." }
$upPart = $m.Substring($up, $down - $up)

# EF must change nothing by itself (no table or column changes in v2.16); our Sql step is skipped
$found = @()
foreach ($op in ([regex]::Split($upPart, 'migrationBuilder\.') | Select-Object -Skip 1)) {
    $name = ([regex]::Match($op, '^\w+')).Value
    if ($name -eq "Sql" -and ($op.Contains("ServicePriceSql.") -or $op.StartsWith("Sql(sql)"))) { continue }
    $found += $name
}
if ($found.Count -gt 0) {
    Write-Host "EF operations in Up(): $($found -join ', ')" -ForegroundColor Red
    Stop-Here "the migration $($mig.Name) changes tables or columns, which v2.16 does not do - send that file to Claude. (To undo it: dotnet ef migrations remove --project $Web)"
}

if (-not $m.Contains("ServicePriceSql.CreateAll")) {
    $nl = "`r`n"
    # Up: usp_AddService v2.16
    $upOpen = $m.IndexOf("{", $m.IndexOf($upSig))
    $upEnd = Block-End $m $upOpen
    $m = $m.Insert($upEnd, "$nl            // database v2.16: usp_AddService - a price is at most 100,000$nl" +
                           "            foreach (var sql in Servisyo.Web.Data.ServicePriceSql.CreateAll) migrationBuilder.Sql(sql);$nl        ")
    # Down: usp_AddService as it was (v2.14)
    $downOpen = $m.IndexOf("{", $m.IndexOf($downSig))
    $m = $m.Insert($downOpen + 1, "$nl            // database v2.16 undone: usp_AddService as it was (v2.14)$nl" +
                                  "            foreach (var sql in Servisyo.Web.Data.ServicePriceSql.RestoreOld) migrationBuilder.Sql(sql);$nl")
    [System.IO.File]::WriteAllText($mig.FullName, $m)
    Write-Host "Added the ServicePriceSql steps to $($mig.Name)."
    dotnet build | Out-Host
    if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed after adding the SQL steps - send $($mig.Name) to Claude." }
}
$migId = [System.IO.Path]::GetFileNameWithoutExtension($mig.Name)
Write-Host "OK: $migId only re-creates usp_AddService (price at most 100,000)." -ForegroundColor Green

$applied = (Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'$(Q $migId)'") -eq 1
if ($applied) { Write-Host "Already applied to $Main." }
else {
    # ------------------------------------------------------------ 3. backup
    Say "3. Backup of $Main"
    $backupDir = Join-Path $env:USERPROFILE "Documents\SERVISYO-backups"
    New-Item -ItemType Directory -Force $backupDir | Out-Null
    $bak = Join-Path $backupDir ("SERVISYO-before-v2.16-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".bak")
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
    (SELECT COUNT(*) FROM sys.sql_modules m JOIN sys.objects o ON o.object_id = m.object_id
     WHERE o.name = N'usp_AddService' AND m.[definition] LIKE N'%(v2.16: price at most 100,000)%') AS ADD_SERVICE_V216
"@).Tables[0]
$result | Format-Table -AutoSize | Out-Host
$row = $result.Rows[0]
if ($row.MIGRATION_APPLIED -ne 1 -or $row.ADD_SERVICE_V216 -ne 1) {
    Write-Host "Something is not as expected - send the table above to Claude." -ForegroundColor Red
    exit 1
}

# a live test on your own data, each part inside a transaction that is always rolled back (nothing is kept):
#   1. usp_AddService adds a service priced exactly 100,000
#   2. 100,000.01 is refused (50124, "Enter a price more than 0, up to 100,000.")
Say "Live test (rolled back, nothing is kept)"
$live = (Invoke-Sql $Main @"
SET NOCOUNT ON;
DECLARE @pu INT, @cat INT, @newId INT, @name NVARCHAR(100), @atMax NVARCHAR(400) = NULL, @overMax NVARCHAR(400) = NULL;
SELECT TOP (1) @pu = sp.USER_ID
FROM dbo.SERVICE_PROVIDERS sp JOIN dbo.USERS u ON u.USER_ID = sp.USER_ID
WHERE sp.APPROVAL_STATUS = N'Approved' AND u.ACCOUNT_STATUS = N'Active'
ORDER BY sp.PROVIDER_ID;
SET @cat = (SELECT TOP (1) CATEGORY_ID FROM dbo.SERVICE_CATEGORIES WHERE IS_ACTIVE = 1 ORDER BY CATEGORY_ID);
IF @pu IS NOT NULL AND @cat IS NOT NULL
BEGIN
    SET @name = N'Live test v2.16 ' + LEFT(REPLACE(CONVERT(NVARCHAR(36), NEWID()), N'-', N''), 8);
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.usp_AddService @ProviderUserId = @pu, @CategoryId = @cat, @ServiceName = @name, @Description = NULL,
             @Price = 100000, @DurationMinutes = 60, @NewServiceId = @newId OUTPUT;
        SET @atMax = CASE WHEN EXISTS (SELECT 1 FROM dbo.SERVICES WHERE SERVICE_ID = @newId AND PRICE = 100000) THEN N'ADDED' ELSE N'NOT ADDED' END;
    END TRY
    BEGIN CATCH SET @atMax = CONCAT(ERROR_NUMBER(), N': ', ERROR_MESSAGE()); END CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    SET @name = N'Live test v2.16 ' + LEFT(REPLACE(CONVERT(NVARCHAR(36), NEWID()), N'-', N''), 8);
    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.usp_AddService @ProviderUserId = @pu, @CategoryId = @cat, @ServiceName = @name, @Description = NULL,
             @Price = 100000.01, @DurationMinutes = 60, @NewServiceId = @newId OUTPUT;
        SET @overMax = N'ACCEPTED';
    END TRY
    BEGIN CATCH SET @overMax = CONCAT(ERROR_NUMBER(), N': ', ERROR_MESSAGE()); END CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
END
SELECT @atMax AS PRICE_100000, @overMax AS PRICE_100000_01;
"@).Tables[0]
$live | Format-List | Out-Host
$l = $live.Rows[0]
$bad = $false
if ($l.PRICE_100000 -is [DBNull]) { Write-Host "(live test skipped: no active, approved provider or no active category)" }
else {
    if ("$($l.PRICE_100000)" -ne "ADDED") { $bad = $true }
    if ("$($l.PRICE_100000_01)" -ne "50124: Enter a price more than 0, up to 100,000.") { $bad = $true }
}
if ($bad) {
    Write-Host "The live test did not give the expected result - send the text above to Claude. (It was rolled back: nothing was kept.)" -ForegroundColor Red
    exit 1
}
Write-Host ""
Write-Host "DONE: $Main is on database v2.16 - a service price is at most 100,000." -ForegroundColor Green
Write-Host "Next: dotnet run --project $Web, then try Provider > My Services > Add Service (a price over 100,000 cannot be typed), Admin > Users > + Register Admin with a middle initial, and Export PDF Report > All."
