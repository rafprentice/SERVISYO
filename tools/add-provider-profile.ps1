# SERVISYO database v2.14 ("ProviderProfileRequests"): four provider improvements.
#   - Registration: the middle name is optional; a base fee is 1 to 100,000 PHP (usp_RegisterProvider v2.14)
#   - Services: one name per provider PER CATEGORY (UNIQUE index UX_SERVICES_PROVIDER_CATEGORY_NAME), and a price is
#     more than 0 and at least the provider's base fee (usp_AddService v2.14)
#   - Request Name Change became Request PROFILE Change: PROVIDER_NAME_CHANGE_REQUESTS gets BUSINESS_NAME, PHONE_NUMBER,
#     ADDRESS and BASE_FEE (empty for the requests you already have) and CHECK CK_PROVIDER_NAME_CHANGE_REQUESTS_PROFILE;
#     usp_GetNotifications v2.14 says "profile change"
#   - Change Password on the provider's My Profile (no database change)
#   The SQL steps are Servisyo.Web.Data.ProviderProfileSql, added to the migration by this script.
#
# Run from the repo root:   powershell -ExecutionPolicy Bypass -File tools\add-provider-profile.ps1
#
# What it does, stopping at the FIRST problem (SERVISYO is not changed until you type YES):
#   0. a read-only look at SERVISYO: two services with the same name in one category would block the new UNIQUE index
#   1. build + run all tests
#   2. create the EF migration "ProviderProfileRequests", check that EF only adds the four columns, the CHECK and the
#      index, and add the ProviderProfileSql steps to it
#   3. BACKUP of SERVISYO to Documents\SERVISYO-backups (COPY_ONLY)
#   4. only if you type YES: update SERVISYO, then check it, and a live test inside transactions that are always
#      ROLLED BACK (nothing is kept)
# Safe to run again: anything already done is skipped. Nothing in your data is changed by this script: a duplicate
# service name is only LISTED, you rename it yourself (Provider > My Services > Edit Service).
$ErrorActionPreference = "Stop"
$Server = "(localdb)\MSSQLLocalDB"
$Main = "SERVISYO"
$Web = "src\Servisyo.Web"
$MigDir = "$Web\Migrations"
$Index = "UX_SERVICES_PROVIDER_CATEGORY_NAME"
$Check = "CK_PROVIDER_NAME_CHANGE_REQUESTS_PROFILE"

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

# ---------------------------------------------------------------- 0. the files from the zip must be here, v2.13 first
if (-not (Test-Path "$Web\Data\ProviderProfileSql.cs")) { Stop-Here "$Web\Data\ProviderProfileSql.cs is missing - extract the zip in the repo root first." }
$ctx = [System.IO.File]::ReadAllText((Resolve-Path "$Web\Data\ServisyoDbContext.cs").Path)
if (-not $ctx.Contains("NameChangeProfileCheck") -or -not $ctx.Contains($Index)) { Stop-Here "Data\ServisyoDbContext.cs is not the v2.14 one - extract the zip in the repo root first." }
$v213 = Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]MoneyColumns'"
if ($v213 -ne 1) { Stop-Here "$Main is not on database v2.13 yet. Run tools\add-money-columns.ps1 first." }
function Find-Migration { Get-ChildItem $MigDir -Filter "*_ProviderProfileRequests.cs" | Where-Object { $_.Name -notlike "*.Designer.cs" } | Sort-Object Name | Select-Object -Last 1 }

Say "0. Services with the same name twice in one category (read-only)"
# the same grouping the UNIQUE index will use: the database's own (case-insensitive) comparison of SERVICE_NAME
$dupes = (Invoke-Sql $Main @"
SELECT s.PROVIDER_ID, sp.BUSINESS_NAME, s.CATEGORY_ID, c.CATEGORY_NAME, s.SERVICE_ID, s.SERVICE_NAME, s.PRICE, s.IS_ACTIVE
FROM dbo.SERVICES s
JOIN dbo.SERVICE_PROVIDERS sp ON sp.PROVIDER_ID = s.PROVIDER_ID
JOIN dbo.SERVICE_CATEGORIES c ON c.CATEGORY_ID = s.CATEGORY_ID
WHERE EXISTS (SELECT 1 FROM dbo.SERVICES o
              WHERE o.PROVIDER_ID = s.PROVIDER_ID AND o.CATEGORY_ID = s.CATEGORY_ID AND o.SERVICE_NAME = s.SERVICE_NAME
                AND o.SERVICE_ID <> s.SERVICE_ID)
ORDER BY s.PROVIDER_ID, s.CATEGORY_ID, s.SERVICE_NAME, s.SERVICE_ID;
"@).Tables[0]
$applied = $false
$mig0 = Find-Migration
if ($mig0) {
    $id0 = [System.IO.Path]::GetFileNameWithoutExtension($mig0.Name)
    $applied = (Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'$(Q $id0)'") -eq 1
}
if ($dupes.Rows.Count -gt 0 -and -not $applied) {
    $dupes | Format-Table -AutoSize | Out-Host
    Stop-Here "the services above have the same name twice in one category, which v2.14 does not allow. Sign in as that provider, open My Services and rename (Edit Service) or move one of them to another category, then run this script again. (Nothing was changed.)"
}
Write-Host "No provider has the same service name twice in one category." -ForegroundColor Green

# information only: older prices below the base fee (or 0) stay as they are
$low = Scalar $Main @"
SELECT COUNT(*) FROM dbo.SERVICES s JOIN dbo.SERVICE_PROVIDERS sp ON sp.PROVIDER_ID = s.PROVIDER_ID
WHERE s.PRICE <= 0 OR s.PRICE < ISNULL(sp.BASE_FEE, 0)
"@
if ($low -gt 0) { Write-Host "Note: $low service(s) are priced at 0 or below their provider's base fee. They keep their prices; a new or changed price must reach the base fee." -ForegroundColor Yellow }
$pending = Scalar $Main "SELECT COUNT(*) FROM dbo.PROVIDER_NAME_CHANGE_REQUESTS WHERE STATUS = N'Pending'"
if ($pending -gt 0) { Write-Host "Note: $pending name change request(s) are waiting. They stay name-only requests and can be answered as before." -ForegroundColor Yellow }

# the two new names must be free (made by nobody else)
$taken = Scalar $Main @"
SELECT (SELECT COUNT(*) FROM sys.indexes WHERE name = N'$Index' AND object_id <> OBJECT_ID(N'dbo.SERVICES'))
     + (SELECT COUNT(*) FROM sys.objects WHERE name = N'$Check' AND parent_object_id <> OBJECT_ID(N'dbo.PROVIDER_NAME_CHANGE_REQUESTS'))
"@
if ($taken -ne 0) { Stop-Here "an index or constraint named $Index or $Check already exists on another table - send this line to Claude." }

# ---------------------------------------------------------------- 1. build + tests
Say "1. Build and tests"
dotnet build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed - send the errors above to Claude." }
dotnet test --no-build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "some tests failed - send the result above to Claude." }

# ---------------------------------------------------------------- 2. the migration
Say "2. The EF migration ProviderProfileRequests"
$mig = Find-Migration
if (-not $mig) {
    Ef @("migrations", "add", "ProviderProfileRequests")
    $mig = Find-Migration
    if (-not $mig) { Stop-Here "dotnet ef did not create the ProviderProfileRequests migration - send the text above to Claude." }
}
$m = [System.IO.File]::ReadAllText($mig.FullName)
$upSig = "protected override void Up(MigrationBuilder migrationBuilder)"
$downSig = "protected override void Down(MigrationBuilder migrationBuilder)"
$up = $m.IndexOf($upSig); $down = $m.IndexOf($downSig)
if ($up -lt 0 -or $down -lt 0) { Stop-Here "unexpected migration file $($mig.Name) - send it to Claude." }
$upPart = $m.Substring($up, $down - $up)

# EF must only add the four columns, the CHECK and the UNIQUE index (and drop the single-column PROVIDER_ID index the new
# one replaces); our Sql steps are skipped
$found = @()
Write-Host "EF operations in Up():"
foreach ($op in ([regex]::Split($upPart, 'migrationBuilder\.') | Select-Object -Skip 1)) {
    $name = ([regex]::Match($op, '^\w+')).Value
    if ($name -eq "Sql" -and ($op.Contains("ProviderProfileSql.") -or $op.StartsWith("Sql(sql)"))) { continue }
    $what = ([regex]::Match($op, '\bname: "(\w+)"')).Groups[1].Value
    $t = ([regex]::Match($op, '\btable: "(\w+)"')).Groups[1].Value
    $line = "$name $t $what"
    Write-Host "  $line"
    $found += $line
}
$expected = @(
    "AddColumn PROVIDER_NAME_CHANGE_REQUESTS ADDRESS",
    "AddColumn PROVIDER_NAME_CHANGE_REQUESTS BASE_FEE",
    "AddColumn PROVIDER_NAME_CHANGE_REQUESTS BUSINESS_NAME",
    "AddColumn PROVIDER_NAME_CHANGE_REQUESTS PHONE_NUMBER",
    "CreateIndex SERVICES $Index",
    "AddCheckConstraint PROVIDER_NAME_CHANGE_REQUESTS $Check")
$allowed = $expected + @("DropIndex SERVICES IX_SERVICES_PROVIDER_ID")      # the new index starts with PROVIDER_ID
$missing = @($expected | Where-Object { $_ -notin $found })
$extra = @($found | Where-Object { $_ -notin $allowed })
$wrong = @()
if (([regex]::Matches($upPart, 'type: "money"')).Count -ne 1) { $wrong += "type: ""money"" should appear once (BASE_FEE)" }
if (([regex]::Matches($upPart, 'unique: true')).Count -ne 1) { $wrong += "unique: true should appear once (the new index)" }
if (([regex]::Matches($upPart, 'nullable: false')).Count -ne 0) { $wrong += "a new column is NOT NULL (all four must allow NULL)" }
if ($missing.Count -gt 0 -or $extra.Count -gt 0 -or $wrong.Count -gt 0) {
    if ($missing.Count -gt 0) { Write-Host "Missing: $($missing -join '; ')" -ForegroundColor Red }
    if ($extra.Count -gt 0) { Write-Host "Not expected: $($extra -join '; ')" -ForegroundColor Red }
    if ($wrong.Count -gt 0) { Write-Host "Not as expected: $($wrong -join '; ')" -ForegroundColor Red }
    Stop-Here "the migration $($mig.Name) is not only the v2.14 changes - send that file to Claude. (To undo it: dotnet ef migrations remove --project $Web)"
}

if (-not $m.Contains("ProviderProfileSql.CreateAll")) {
    $nl = "`r`n"
    # Up: LAST the three procedures (the bell reads the new columns)
    $upOpen = $m.IndexOf("{", $m.IndexOf($upSig))
    $upEnd = Block-End $m $upOpen
    $m = $m.Insert($upEnd, "$nl            // database v2.14: usp_RegisterProvider, usp_AddService and usp_GetNotifications v2.14$nl" +
                           "            foreach (var sql in Servisyo.Web.Data.ProviderProfileSql.CreateAll) migrationBuilder.Sql(sql);$nl        ")
    # Down: FIRST the three as they were (before EF removes the columns the v2.14 bell reads)
    $downOpen = $m.IndexOf("{", $m.IndexOf($downSig))
    $m = $m.Insert($downOpen + 1, "$nl            // database v2.14 undone: the three procedures as they were (v2.13, v2.13, v2.12)$nl" +
                                  "            foreach (var sql in Servisyo.Web.Data.ProviderProfileSql.RestoreOld) migrationBuilder.Sql(sql);$nl")
    [System.IO.File]::WriteAllText($mig.FullName, $m)
    Write-Host "Added the ProviderProfileSql steps to $($mig.Name)."
    dotnet build | Out-Host
    if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed after adding the SQL steps - send $($mig.Name) to Claude." }
}
$migId = [System.IO.Path]::GetFileNameWithoutExtension($mig.Name)
Write-Host "OK: $migId adds the profile change columns, their CHECK and the one-name-per-category index." -ForegroundColor Green

$applied = (Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'$(Q $migId)'") -eq 1
if ($applied) { Write-Host "Already applied to $Main." }
else {
    # ------------------------------------------------------------ 3. backup
    Say "3. Backup of $Main"
    $backupDir = Join-Path $env:USERPROFILE "Documents\SERVISYO-backups"
    New-Item -ItemType Directory -Force $backupDir | Out-Null
    $bak = Join-Path $backupDir ("SERVISYO-before-v2.14-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".bak")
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
    (SELECT COUNT(*) FROM (VALUES (N'BUSINESS_NAME', N'nvarchar', 310), (N'PHONE_NUMBER', N'nvarchar', 22),
                                  (N'ADDRESS', N'nvarchar', 510), (N'BASE_FEE', N'money', 8)) c (C, T, L)
     JOIN sys.columns sc ON sc.object_id = OBJECT_ID(N'dbo.PROVIDER_NAME_CHANGE_REQUESTS') AND sc.name = c.C
     WHERE TYPE_NAME(sc.system_type_id) = c.T AND sc.max_length = c.L AND sc.is_nullable = 1) AS NEW_COLUMNS,
    (SELECT COUNT(*) FROM sys.check_constraints WHERE name = N'$Check'
        AND parent_object_id = OBJECT_ID(N'dbo.PROVIDER_NAME_CHANGE_REQUESTS') AND is_disabled = 0 AND is_not_trusted = 0) AS PROFILE_CHECK,
    (SELECT COUNT(*) FROM sys.indexes WHERE name = N'$Index' AND object_id = OBJECT_ID(N'dbo.SERVICES') AND is_unique = 1) AS NAME_INDEX,
    (SELECT COUNT(*) FROM sys.sql_modules m JOIN sys.objects o ON o.object_id = m.object_id
     WHERE (o.name = N'usp_RegisterProvider' AND m.definition LIKE N'%v2.14: optional middle name%')
        OR (o.name = N'usp_AddService' AND m.definition LIKE N'%v2.14: one name per category%')
        OR (o.name = N'usp_GetNotifications' AND m.definition LIKE N'%asks to change their profile details%')) AS PROCEDURES_V214
"@).Tables[0]
$result | Format-Table -AutoSize | Out-Host
$row = $result.Rows[0]
if ($row.MIGRATION_APPLIED -ne 1 -or $row.NEW_COLUMNS -ne 4 -or $row.PROFILE_CHECK -ne 1 -or $row.NAME_INDEX -ne 1 -or $row.PROCEDURES_V214 -ne 3) {
    Write-Host "Something is not as expected - send the table above to Claude." -ForegroundColor Red
    exit 1
}

# a live test on your own data, each part inside a transaction that is always rolled back (nothing is kept):
#   1. usp_AddService refuses a price below the provider's base fee (50124)
#   2. at exactly the base fee it adds the service; the same name again in the same category is refused (50126)
#   3. half a profile change request (a business name without the rest) is refused by the CHECK (547)
Say "Live test (rolled back, nothing is kept)"
$live = (Invoke-Sql $Main @"
SET NOCOUNT ON;
DECLARE @pu INT, @pv INT, @cat INT, @fee MONEY, @newId INT, @name NVARCHAR(100),
        @below NVARCHAR(400) = NULL, @atFee NVARCHAR(400) = NULL, @twice NVARCHAR(400) = NULL, @half NVARCHAR(400) = NULL;
SELECT TOP (1) @pu = sp.USER_ID, @fee = sp.BASE_FEE
FROM dbo.SERVICE_PROVIDERS sp JOIN dbo.USERS u ON u.USER_ID = sp.USER_ID
WHERE sp.APPROVAL_STATUS = N'Approved' AND u.ACCOUNT_STATUS = N'Active' AND sp.BASE_FEE >= 2
ORDER BY sp.PROVIDER_ID;
SET @cat = (SELECT TOP (1) CATEGORY_ID FROM dbo.SERVICE_CATEGORIES WHERE IS_ACTIVE = 1 ORDER BY CATEGORY_ID);
SET @name = N'Live test v2.14 ' + LEFT(REPLACE(CONVERT(NVARCHAR(36), NEWID()), N'-', N''), 8);
IF @pu IS NOT NULL AND @cat IS NOT NULL
BEGIN
    BEGIN TRY
        BEGIN TRANSACTION;
        DECLARE @lower MONEY = @fee - 1;
        EXEC dbo.usp_AddService @ProviderUserId = @pu, @CategoryId = @cat, @ServiceName = @name, @Description = NULL,
             @Price = @lower, @DurationMinutes = 60, @NewServiceId = @newId OUTPUT;
        SET @below = N'ACCEPTED';
    END TRY
    BEGIN CATCH SET @below = CONCAT(ERROR_NUMBER(), N': ', ERROR_MESSAGE()); END CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;

    BEGIN TRY
        BEGIN TRANSACTION;
        EXEC dbo.usp_AddService @ProviderUserId = @pu, @CategoryId = @cat, @ServiceName = @name, @Description = NULL,
             @Price = @fee, @DurationMinutes = 60, @NewServiceId = @newId OUTPUT;
        SET @atFee = CASE WHEN EXISTS (SELECT 1 FROM dbo.SERVICES WHERE SERVICE_ID = @newId AND PRICE = @fee) THEN N'ADDED' ELSE N'NOT ADDED' END;
        DECLARE @upper NVARCHAR(100) = UPPER(@name);
        EXEC dbo.usp_AddService @ProviderUserId = @pu, @CategoryId = @cat, @ServiceName = @upper, @Description = NULL,
             @Price = @fee, @DurationMinutes = 60, @NewServiceId = @newId OUTPUT;
        SET @twice = N'ACCEPTED';
    END TRY
    BEGIN CATCH SET @twice = CONCAT(ERROR_NUMBER(), N': ', ERROR_MESSAGE()); END CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
END

SET @pv = (SELECT TOP (1) PROVIDER_ID FROM dbo.SERVICE_PROVIDERS ORDER BY PROVIDER_ID);
IF @pv IS NOT NULL
BEGIN
    BEGIN TRY
        BEGIN TRANSACTION;
        INSERT INTO dbo.PROVIDER_NAME_CHANGE_REQUESTS (PROVIDER_ID, FIRST_NAME, LAST_NAME, BUSINESS_NAME, REASON, STATUS, REQUESTED_AT)
        VALUES (@pv, N'Live', N'Test', N'Half Request', N'Live test v2.14 (rolled back)', N'Rejected', SYSUTCDATETIME());
        SET @half = N'ACCEPTED';
    END TRY
    BEGIN CATCH SET @half = CONCAT(ERROR_NUMBER(), N': ', ERROR_MESSAGE()); END CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
END
SELECT @below AS BELOW_BASE_FEE, @atFee AS AT_BASE_FEE, @twice AS SAME_NAME_SAME_CATEGORY, @half AS HALF_PROFILE_REQUEST;
"@).Tables[0]
$live | Format-List | Out-Host
$l = $live.Rows[0]
$bad = $false
if ($l.BELOW_BASE_FEE -is [DBNull]) { Write-Host "(usp_AddService part skipped: no active, approved provider with a base fee of 2 or more, or no active category)" }
else {
    if (-not "$($l.BELOW_BASE_FEE)".StartsWith("50124: The price must be at least your base fee")) { $bad = $true }
    if ("$($l.AT_BASE_FEE)" -ne "ADDED") { $bad = $true }
    if ("$($l.SAME_NAME_SAME_CATEGORY)" -ne "50126: You already have a service with this name under this category.") { $bad = $true }
}
if ($l.HALF_PROFILE_REQUEST -is [DBNull]) { Write-Host "(CHECK part skipped: no provider)" }
elseif (-not "$($l.HALF_PROFILE_REQUEST)".StartsWith("547:")) { $bad = $true }

if ($bad) {
    Write-Host "The live test did not give the expected result - send the text above to Claude. (It was rolled back: nothing was kept.)" -ForegroundColor Red
    exit 1
}
Write-Host ""
Write-Host "DONE: $Main is on database v2.14 - optional middle name, one service name per category, prices from the base fee, profile change requests." -ForegroundColor Green
Write-Host "Next: dotnet run --project $Web, then try it as a provider (My Services, My Profile > Request Profile Change and Change Password) and as an administrator (Profile Changes)."
