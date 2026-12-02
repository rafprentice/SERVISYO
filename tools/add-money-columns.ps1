# SERVISYO database v2.13 ("MoneyColumns"): every peso amount is MONEY (no DECIMAL any more).
#   - SERVICES.PRICE, BOOKING_SERVICES.PRICE_SNAPSHOT, BOOKINGS.TOTAL_FEE: DECIMAL(10,2) NOT NULL -> MONEY NOT NULL
#   - SERVICE_PROVIDERS.BASE_FEE: DECIMAL(10,2) NULL -> MONEY NULL
#   - the CHECKs CK_SERVICES_PRICE, CK_BOOKINGS_FEE, CK_PROVIDERS_COUNTS and the new CK_BOOKING_SERVICES_PRICE: 0 or more
#     and at most 2 decimals (MONEY keeps 4 decimals, DECIMAL(10,2) kept 2, so the database itself keeps centavos)
#   - usp_RegisterProvider, usp_AddService, usp_CreateBooking, usp_ApproveAndPay, usp_GetMonthlyReport: their peso
#     DECIMALs become MONEY (Servisyo.Web.Data.MoneyColumnsSql, added to the migration by this script)
#   AVG_RATING stays DECIMAL(2,1): a rating, not money. No amount changes: 650.00 stays 650.00 (checked below).
#
# Run from the repo root:   powershell -ExecutionPolicy Bypass -File tools\add-money-columns.ps1
#
# What it does, stopping at the FIRST problem (SERVISYO is not changed until you type YES):
#   0. a read-only look at SERVISYO: the four columns now, and anything that would block changing their type
#   1. build + run all tests
#   2. create the EF migration "MoneyColumns", check that EF only changes the four columns and the four CHECKs, and add
#      the MoneyColumnsSql steps to it
#   3. BACKUP of SERVISYO to Documents\SERVISYO-backups (COPY_ONLY)
#   4. only if you type YES: update SERVISYO, then check it - every amount the same as before, and a live test inside
#      a transaction that is always ROLLED BACK (nothing is kept)
# Safe to run again: anything already done is skipped. (A function that was saved together with the design file's
# table list - a comment - is saved again without it, after a separate YES; see "a function saved together with".)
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

# The four columns, as (table, column).
$MoneyColumns = "(N'SERVICES', N'PRICE'), (N'BOOKING_SERVICES', N'PRICE_SNAPSHOT'), (N'BOOKINGS', N'TOTAL_FEE'), (N'SERVICE_PROVIDERS', N'BASE_FEE')"

# Every amount, row by row: the number of rows, the total and a checksum of (id, amount). Run before and after the
# update: they must be the same (650.00 as DECIMAL and 650.00 as MONEY give the same numbers here).
$TotalsSql = @"
SELECT
    (SELECT CONCAT(COUNT(*), N' / ', CAST(ISNULL(SUM(CAST(PRICE AS DECIMAL(38,4))), 0) AS DECIMAL(38,4)), N' / ',
                   ISNULL(CHECKSUM_AGG(CHECKSUM(SERVICE_ID, CAST(PRICE AS DECIMAL(19,4)))), 0)) FROM dbo.SERVICES) AS SERVICES_PRICE,
    (SELECT CONCAT(COUNT(*), N' / ', CAST(ISNULL(SUM(CAST(PRICE_SNAPSHOT AS DECIMAL(38,4))), 0) AS DECIMAL(38,4)), N' / ',
                   ISNULL(CHECKSUM_AGG(CHECKSUM(BOOKING_SERVICE_ID, CAST(PRICE_SNAPSHOT AS DECIMAL(19,4)))), 0)) FROM dbo.BOOKING_SERVICES) AS BOOKING_SERVICES_PRICE_SNAPSHOT,
    (SELECT CONCAT(COUNT(*), N' / ', CAST(ISNULL(SUM(CAST(TOTAL_FEE AS DECIMAL(38,4))), 0) AS DECIMAL(38,4)), N' / ',
                   ISNULL(CHECKSUM_AGG(CHECKSUM(BOOKING_ID, CAST(TOTAL_FEE AS DECIMAL(19,4)))), 0)) FROM dbo.BOOKINGS) AS BOOKINGS_TOTAL_FEE,
    (SELECT CONCAT(COUNT(BASE_FEE), N' / ', CAST(ISNULL(SUM(CAST(BASE_FEE AS DECIMAL(38,4))), 0) AS DECIMAL(38,4)), N' / ',
                   ISNULL(CHECKSUM_AGG(CHECKSUM(PROVIDER_ID, CAST(BASE_FEE AS DECIMAL(19,4)))), 0)) FROM dbo.SERVICE_PROVIDERS) AS PROVIDERS_BASE_FEE
"@

# ---------------------------------------------------------------- 0. the files from the zip must be here, v2.12 first
if (-not (Test-Path "$Web\Data\MoneyColumnsSql.cs")) { Stop-Here "$Web\Data\MoneyColumnsSql.cs is missing - extract the zip in the repo root first." }
$ctx = [System.IO.File]::ReadAllText((Resolve-Path "$Web\Data\ServisyoDbContext.cs").Path)
if (-not $ctx.Contains('HaveColumnType("money")')) { Stop-Here "Data\ServisyoDbContext.cs does not map decimal to money - extract the zip in the repo root first." }
$v212 = Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]StartWindow'"
if ($v212 -ne 1) { Stop-Here "$Main is not on database v2.12 yet. Run tools\add-start-window.ps1 first." }
function Find-Migration { Get-ChildItem $MigDir -Filter "*_MoneyColumns.cs" | Where-Object { $_.Name -notlike "*.Designer.cs" } | Sort-Object Name | Select-Object -Last 1 }

Say "0. The four money columns in $Main now (read-only)"
$cols = (Invoke-Sql $Main @"
SELECT c.T AS TABLE_NAME, c.C AS COLUMN_NAME,
       CASE WHEN TYPE_NAME(sc.system_type_id) = N'decimal' THEN CONCAT(N'decimal(', sc.[precision], N',', sc.[scale], N')')
            ELSE TYPE_NAME(sc.system_type_id) END AS COLUMN_TYPE,
       CASE sc.is_nullable WHEN 1 THEN N'NULL' ELSE N'NOT NULL' END AS NULLS_ALLOWED
FROM (VALUES $MoneyColumns) c (T, C)
LEFT JOIN sys.columns sc ON sc.object_id = OBJECT_ID(N'dbo.' + c.T) AND sc.name = c.C;
"@).Tables[0]
$cols | Format-Table -AutoSize | Out-Host
$odd = @($cols.Rows | Where-Object { $_.COLUMN_TYPE -isnot [string] -or ($_.COLUMN_TYPE -ne "decimal(10,2)" -and $_.COLUMN_TYPE -ne "money") })
if ($odd.Count -gt 0) {
    Stop-Here "a column above is not decimal(10,2) (or money already). This update was written for decimal(10,2) - send the table above to Claude."
}

# Anything SQL Server would not let ALTER COLUMN go past, that EF does not know about: another CHECK, an index,
# statistics made by hand, a calculated column or a schema-bound object that uses one of the four columns.
$blockers = (Invoke-Sql $Main @"
SET NOCOUNT ON;
DECLARE @cols TABLE (T SYSNAME, C SYSNAME, OBJ INT, COL INT);
INSERT @cols SELECT c.T, c.C, OBJECT_ID(N'dbo.' + c.T), COLUMNPROPERTY(OBJECT_ID(N'dbo.' + c.T), c.C, 'ColumnId') FROM (VALUES $MoneyColumns) c (T, C);
SELECT CONCAT(N'CHECK ', cc.name, N' on ', k.T, N' uses ', k.C) AS BLOCKER
FROM sys.check_constraints cc JOIN @cols k ON k.OBJ = cc.parent_object_id
WHERE cc.definition LIKE N'%[[]' + k.C + N']%'
  AND cc.name NOT IN (N'CK_SERVICES_PRICE', N'CK_BOOKINGS_FEE', N'CK_PROVIDERS_COUNTS', N'CK_BOOKING_SERVICES_PRICE')
UNION ALL
SELECT CONCAT(N'INDEX ', i.name, N' on ', k.T, N' uses ', k.C)
FROM sys.index_columns ic JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
JOIN @cols k ON k.OBJ = ic.object_id AND k.COL = ic.column_id
UNION ALL
SELECT CONCAT(N'STATISTICS ', s.name, N' on ', k.T, N' uses ', k.C)
FROM sys.stats s JOIN sys.stats_columns sc ON sc.object_id = s.object_id AND sc.stats_id = s.stats_id
JOIN @cols k ON k.OBJ = sc.object_id AND k.COL = sc.column_id
WHERE s.user_created = 1
UNION ALL
SELECT CONCAT(N'CALCULATED COLUMN ', cc.name, N' on ', k.T, N' uses ', k.C)
FROM sys.computed_columns cc JOIN @cols k ON k.OBJ = cc.object_id
WHERE cc.definition LIKE N'%[[]' + k.C + N']%'
UNION ALL
SELECT CONCAT(N'SCHEMA-BOUND ', OBJECT_NAME(d.referencing_id), N' uses ', k.T, N'.', k.C)
FROM sys.sql_expression_dependencies d JOIN @cols k ON k.OBJ = d.referenced_id AND k.COL = d.referenced_minor_id
JOIN sys.sql_modules m ON m.object_id = d.referencing_id   -- views and functions only: SQL Server also lists every CHECK here
WHERE d.is_schema_bound_reference = 1 AND m.is_schema_bound = 1
UNION ALL
SELECT CONCAT(N'DEFAULT ', dc.name, N' on ', k.T, N'.', k.C, N' (EF would drop it)')
FROM sys.default_constraints dc JOIN @cols k ON k.OBJ = dc.parent_object_id AND k.COL = dc.parent_column_id;
"@).Tables[0]
if ($blockers.Rows.Count -gt 0) {
    $blockers | Format-Table -AutoSize | Out-Host
    Stop-Here "something above uses one of the four columns and would block (or be lost in) the type change - send the list to Claude."
}
Write-Host "Nothing else uses the four columns: only the three CHECKs EF changes itself." -ForegroundColor Green

# more than 2 decimals cannot happen in DECIMAL(10,2); checked anyway, because the new CHECKs refuse them
$cents = Scalar $Main @"
SELECT (SELECT COUNT(*) FROM dbo.SERVICES WHERE PRICE <> ROUND(PRICE, 2) OR PRICE < 0)
     + (SELECT COUNT(*) FROM dbo.BOOKING_SERVICES WHERE PRICE_SNAPSHOT <> ROUND(PRICE_SNAPSHOT, 2) OR PRICE_SNAPSHOT < 0)
     + (SELECT COUNT(*) FROM dbo.BOOKINGS WHERE TOTAL_FEE <> ROUND(TOTAL_FEE, 2) OR TOTAL_FEE < 0)
     + (SELECT COUNT(*) FROM dbo.SERVICE_PROVIDERS WHERE BASE_FEE <> ROUND(BASE_FEE, 2) OR BASE_FEE < 0)
"@
if ($cents -ne 0) { Stop-Here "$cents amount(s) are negative or have more than 2 decimals: the new CHECKs would refuse them - send this line to Claude." }

# ---------------------------------------------------------------- 1. build + tests
Say "1. Build and tests"
dotnet build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed - send the errors above to Claude." }
dotnet test --no-build | Out-Host
if ($LASTEXITCODE -ne 0) { Stop-Here "some tests failed - send the result above to Claude." }

# ---------------------------------------------------------------- 2. the migration
Say "2. The EF migration MoneyColumns"
$mig = Find-Migration
if (-not $mig) {
    Ef @("migrations", "add", "MoneyColumns")
    $mig = Find-Migration
    if (-not $mig) { Stop-Here "dotnet ef did not create the MoneyColumns migration - send the text above to Claude." }
}
$m = [System.IO.File]::ReadAllText($mig.FullName)
$upSig = "protected override void Up(MigrationBuilder migrationBuilder)"
$downSig = "protected override void Down(MigrationBuilder migrationBuilder)"
$up = $m.IndexOf($upSig); $down = $m.IndexOf($downSig)
if ($up -lt 0 -or $down -lt 0) { Stop-Here "unexpected migration file $($mig.Name) - send it to Claude." }
$upPart = $m.Substring($up, $down - $up)

# EF must only change the four columns and the CHECKs (our Sql steps are skipped)
$found = @()
Write-Host "EF operations in Up():"
foreach ($op in ([regex]::Split($upPart, 'migrationBuilder\.') | Select-Object -Skip 1)) {
    $name = ([regex]::Match($op, '^\w+')).Value
    if ($name -eq "Sql" -and ($op.Contains("MoneyColumnsSql.") -or $op.StartsWith("Sql(sql)"))) { continue }
    $what = ([regex]::Match($op, '\bname: "(\w+)"')).Groups[1].Value
    $t = ([regex]::Match($op, '\btable: "(\w+)"')).Groups[1].Value
    $line = "$name $t $what"
    Write-Host "  $line"
    $found += $line
}
$expected = @(
    "DropCheckConstraint SERVICES CK_SERVICES_PRICE",
    "DropCheckConstraint SERVICE_PROVIDERS CK_PROVIDERS_COUNTS",
    "DropCheckConstraint BOOKINGS CK_BOOKINGS_FEE",
    "AlterColumn SERVICES PRICE",
    "AlterColumn SERVICE_PROVIDERS BASE_FEE",
    "AlterColumn BOOKING_SERVICES PRICE_SNAPSHOT",
    "AlterColumn BOOKINGS TOTAL_FEE",
    "AddCheckConstraint SERVICES CK_SERVICES_PRICE",
    "AddCheckConstraint SERVICE_PROVIDERS CK_PROVIDERS_COUNTS",
    "AddCheckConstraint BOOKINGS CK_BOOKINGS_FEE",
    "AddCheckConstraint BOOKING_SERVICES CK_BOOKING_SERVICES_PRICE")
$missing = @($expected | Where-Object { $_ -notin $found })
$extra = @($found | Where-Object { $_ -notin $expected })
$moneyTimes = ([regex]::Matches($upPart, 'type: "money"')).Count
$oldTimes = ([regex]::Matches($upPart, 'oldType: "decimal\(10,2\)"')).Count
$roundTimes = ([regex]::Matches($upPart, '= ROUND\(\[')).Count
$wrong = @()
if ($moneyTimes -ne 4) { $wrong += "type: ""money"" $moneyTimes times (expected 4)" }
if ($oldTimes -ne 4) { $wrong += "oldType: ""decimal(10,2)"" $oldTimes times (expected 4)" }
if ($roundTimes -ne 4) { $wrong += "the centavo rule ROUND(...) $roundTimes times (expected 4)" }
if ($missing.Count -gt 0 -or $extra.Count -gt 0 -or $wrong.Count -gt 0) {
    if ($missing.Count -gt 0) { Write-Host "Missing: $($missing -join '; ')" -ForegroundColor Red }
    if ($extra.Count -gt 0) { Write-Host "Not expected: $($extra -join '; ')" -ForegroundColor Red }
    if ($wrong.Count -gt 0) { Write-Host "Not as expected: $($wrong -join '; ')" -ForegroundColor Red }
    Stop-Here "the migration $($mig.Name) is not only the money columns - send that file to Claude. (To undo it: dotnet ef migrations remove --project $Web)"
}
# EF drops a CHECK before it changes the column and adds the new one after (otherwise SQL Server refuses the change)
$firstAlter = $upPart.IndexOf("AlterColumn")
$lastDrop = $upPart.LastIndexOf("DropCheckConstraint")
$firstAdd = $upPart.IndexOf("AddCheckConstraint")
$lastAlter = $upPart.LastIndexOf("AlterColumn")
if (-not ($lastDrop -lt $firstAlter -and $lastAlter -lt $firstAdd)) {
    Stop-Here "in $($mig.Name) the CHECKs are not dropped before / added after the column changes - send that file to Claude."
}

if (-not $m.Contains("MoneyColumnsSql.CreateAll")) {
    $nl = "`r`n"
    # Up: LAST the five procedures with MONEY, then the views are refreshed
    $upOpen = $m.IndexOf("{", $m.IndexOf($upSig))
    $upEnd = Block-End $m $upOpen
    $m = $m.Insert($upEnd, "$nl            // database v2.13: the peso amounts of the five procedures are MONEY too; views refreshed$nl" +
                           "            foreach (var sql in Servisyo.Web.Data.MoneyColumnsSql.CreateAll) migrationBuilder.Sql(sql);$nl        ")
    # Down: FIRST the five procedures as they were, LAST the views refreshed (after EF changed the columns back)
    $downOpen = $m.IndexOf("{", $m.IndexOf($downSig))
    $m = $m.Insert($downOpen + 1, "$nl            // database v2.13 undone: the five procedures as they were, then EF changes the columns back$nl" +
                                  "            foreach (var sql in Servisyo.Web.Data.MoneyColumnsSql.RestoreOld) migrationBuilder.Sql(sql);$nl")
    $downOpen = $m.IndexOf("{", $m.IndexOf($downSig))
    $downEnd = Block-End $m $downOpen
    $m = $m.Insert($downEnd, "$nl            // database v2.13 undone: views refreshed after the columns are DECIMAL(10,2) again$nl" +
                             "            foreach (var sql in Servisyo.Web.Data.MoneyColumnsSql.RefreshAfterDown) migrationBuilder.Sql(sql);$nl        ")
    [System.IO.File]::WriteAllText($mig.FullName, $m)
    Write-Host "Added the MoneyColumnsSql steps to $($mig.Name)."
    dotnet build | Out-Host
    if ($LASTEXITCODE -ne 0) { Stop-Here "the build failed after adding the SQL steps - send $($mig.Name) to Claude." }
}
$migId = [System.IO.Path]::GetFileNameWithoutExtension($mig.Name)
Write-Host "OK: $migId changes the four peso columns to MONEY." -ForegroundColor Green

$applied = Scalar $Main "SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'$(Q $migId)'"
$before = $null
if ($applied -eq 1) { Write-Host "Already applied to $Main." }
else {
    $before = (Invoke-Sql $Main $TotalsSql).Tables[0].Rows[0]
    Write-Host "Every amount now (rows / total / checksum) - the same numbers are checked after the update:"
    (Invoke-Sql $Main $TotalsSql).Tables[0] | Format-List | Out-Host

    # ------------------------------------------------------------ 3. backup
    Say "3. Backup of $Main"
    $backupDir = Join-Path $env:USERPROFILE "Documents\SERVISYO-backups"
    New-Item -ItemType Directory -Force $backupDir | Out-Null
    $bak = Join-Path $backupDir ("SERVISYO-before-v2.13-" + (Get-Date -Format "yyyyMMdd-HHmmss") + ".bak")
    [void](Invoke-Sql "master" "BACKUP DATABASE [$Main] TO DISK = N'$(Q $bak)' WITH COPY_ONLY, INIT, CHECKSUM;")
    Write-Host "Backup: $bak"

    # ------------------------------------------------------------ 4. SERVISYO
    Say "4. Update $Main"
    $answer = Read-Host "Type YES to update $Main now (anything else stops here)"
    if ($answer -cne "YES") { Write-Host "Not updated. Run this script again when you are ready."; exit 0 }
    Ef @("database", "update")
}

# ---------------------------------------------------------------- every amount the same as before (right after the update)
if ($before) {
    $after = (Invoke-Sql $Main $TotalsSql).Tables[0].Rows[0]
    $changed = @()
    foreach ($c in @("SERVICES_PRICE", "BOOKING_SERVICES_PRICE_SNAPSHOT", "BOOKINGS_TOTAL_FEE", "PROVIDERS_BASE_FEE")) {
        if ("$($before[$c])" -ne "$($after[$c])") { $changed += "$c before $($before[$c]), after $($after[$c])" }
    }
    if ($changed.Count -gt 0) {
        $changed | ForEach-Object { Write-Host $_ -ForegroundColor Red }
        Write-Host "Some amounts are not the same as before - send the lines above to Claude. The backup has the old ones." -ForegroundColor Red
        exit 1
    }
    Write-Host "Every amount is the same as before the update (rows, totals and checksums)." -ForegroundColor Green
}

# ---------------------------------------------------------------- a function saved together with the design file's table list
# docs\sql\DatabaseDesign-v2.sql begins with PART 1, the tables as a COMMENT (reference only). Until v2.13 there was no GO
# after it, so running the design file saved that comment as part of the first function (fn_DayOfWeek): its code is
# right, but its saved text also holds the old table list (BASE_FEE DECIMAL(10,2) ...). Such a function is saved again
# from its own statement: the text from "FUNCTION dbo.<name>" on, with CREATE OR ALTER in front (the same code, without
# the comment). The statement is found by the object's own name, so it does not matter how SQL Server stored the first
# word (CREATE / CREATE OR ALTER / ALTER). Nothing else changes.
$listSql = @"
SELECT o.name AS OBJECT_NAME, o.type_desc AS OBJECT_TYPE, k.AT AS FOUND_AT,
       CASE WHEN k.AT > 30
             AND SUBSTRING(m.definition, k.AT + LEN(t.OBJ_KEY), 1) IN (N' ', N'(', NCHAR(13), NCHAR(10), NCHAR(9))
             AND (RTRIM(REPLACE(REPLACE(REPLACE(SUBSTRING(m.definition, k.AT - 30, 30), NCHAR(13), N' '), NCHAR(10), N' '), NCHAR(9), N' ')) LIKE N'%CREATE'
                  OR RTRIM(REPLACE(REPLACE(REPLACE(SUBSTRING(m.definition, k.AT - 30, 30), NCHAR(13), N' '), NCHAR(10), N' '), NCHAR(9), N' ')) LIKE N'%ALTER')
            THEN 1 ELSE 0 END AS STATEMENT_FOUND,
       LEFT(REPLACE(REPLACE(SUBSTRING(m.definition, CASE WHEN k.AT > 30 THEN k.AT - 30 ELSE 1 END, 110), NCHAR(13), N' '), NCHAR(10), N' | '), 110) AS AROUND_IT
FROM sys.sql_modules m
JOIN sys.objects o ON o.object_id = m.object_id
CROSS APPLY (SELECT CASE o.type WHEN 'P' THEN N'PROCEDURE' WHEN 'V' THEN N'VIEW' WHEN 'TR' THEN N'TRIGGER' ELSE N'FUNCTION' END
                    + N' dbo.' + o.name AS OBJ_KEY) t
CROSS APPLY (SELECT CHARINDEX(t.OBJ_KEY, m.definition) AS AT) k
WHERE m.definition LIKE N'%PART 1 - TABLES (REFERENCE ONLY - NOT EXECUTED)%'
ORDER BY o.name;
"@
$withList = (Invoke-Sql $Main $listSql).Tables[0]
if ($withList.Rows.Count -gt 0) {
    Say "Saved together with the design file's table list (a comment, not code)"
    $withList | Format-List | Out-Host
    if (@($withList.Rows | Where-Object { $_.STATEMENT_FOUND -ne 1 }).Count -gt 0) {
        Write-Host "The statement of an object above was not found after the comment - send the text above to Claude. Nothing was changed." -ForegroundColor Red
        exit 1
    }
    Write-Host "These are saved again from their own statement (AROUND_IT shows where it starts): the same code, without the comment in front."
    $answer = Read-Host "Type YES to save them again (anything else stops here; v2.13 itself is already done)"
    if ($answer -cne "YES") { Write-Host "Not changed. Run this script again when you are ready."; exit 0 }
    $resaved = (Invoke-Sql $Main @"
SET NOCOUNT ON;
SET XACT_ABORT ON;
DECLARE @name SYSNAME, @key NVARCHAR(300), @def NVARCHAR(MAX), @sql NVARCHAR(MAX), @at INT, @done INT = 0;
DECLARE listed CURSOR LOCAL FAST_FORWARD FOR
    SELECT o.name, CASE o.type WHEN 'P' THEN N'PROCEDURE' WHEN 'V' THEN N'VIEW' WHEN 'TR' THEN N'TRIGGER' ELSE N'FUNCTION' END + N' dbo.' + o.name,
           m.definition
    FROM sys.sql_modules m JOIN sys.objects o ON o.object_id = m.object_id
    WHERE m.definition LIKE N'%PART 1 - TABLES (REFERENCE ONLY - NOT EXECUTED)%';
BEGIN TRANSACTION;
OPEN listed;
FETCH NEXT FROM listed INTO @name, @key, @def;
WHILE @@FETCH_STATUS = 0
BEGIN
    SET @at = CHARINDEX(@key, @def);
    IF @at > 30
    BEGIN
        SET @sql = N'CREATE OR ALTER ' + SUBSTRING(@def, @at, DATALENGTH(@def));
        EXEC sys.sp_executesql @sql;
        SET @done += 1;
    END
    FETCH NEXT FROM listed INTO @name, @key, @def;
END
CLOSE listed;
DEALLOCATE listed;
COMMIT TRANSACTION;
SELECT @done AS SAVED_AGAIN,
       (SELECT COUNT(*) FROM sys.sql_modules WHERE definition LIKE N'%PART 1 - TABLES (REFERENCE ONLY - NOT EXECUTED)%') AS STILL_WITH_THE_LIST;
"@).Tables[0]
    $resaved | Format-Table -AutoSize | Out-Host
    if ($resaved.Rows[0].STILL_WITH_THE_LIST -ne 0) {
        Write-Host "Something still has the table list in front - send the table above to Claude." -ForegroundColor Red
        exit 1
    }
}

# ---------------------------------------------------------------- the checks
$result = (Invoke-Sql $Main @"
SELECT
    (SELECT COUNT(*) FROM dbo.__EFMigrationsHistory WHERE MigrationId = N'$(Q $migId)') AS MIGRATION_APPLIED,
    (SELECT COUNT(*) FROM (VALUES $MoneyColumns) c (T, C)
     JOIN sys.columns sc ON sc.object_id = OBJECT_ID(N'dbo.' + c.T) AND sc.name = c.C
     WHERE sc.system_type_id = TYPE_ID(N'money')
       AND sc.is_nullable = CASE WHEN c.C = N'BASE_FEE' THEN 1 ELSE 0 END) AS MONEY_COLUMNS,
    (SELECT COUNT(*) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.SERVICE_PROVIDERS') AND name = N'AVG_RATING'
        AND system_type_id = TYPE_ID(N'decimal') AND [precision] = 2 AND [scale] = 1) AS RATING_STILL_DECIMAL,
    (SELECT COUNT(*) FROM sys.check_constraints
     WHERE name IN (N'CK_SERVICES_PRICE', N'CK_BOOKING_SERVICES_PRICE', N'CK_BOOKINGS_FEE', N'CK_PROVIDERS_COUNTS')
       AND definition LIKE N'%round(%,(2))%' AND is_disabled = 0 AND is_not_trusted = 0) AS CENTAVO_CHECKS,
    (SELECT COUNT(*) FROM sys.sql_modules m JOIN sys.objects o ON o.object_id = m.object_id
     WHERE o.name IN (N'usp_RegisterProvider', N'usp_AddService', N'usp_CreateBooking', N'usp_ApproveAndPay', N'usp_GetMonthlyReport')
       AND m.definition LIKE N'%v2.13: peso amounts are MONEY%') AS PROCEDURES_V213,
    (SELECT COUNT(*) FROM sys.sql_modules m
     WHERE m.definition LIKE N'%SERVISYO-DB-V2%'
       AND (m.definition LIKE N'%DECIMAL(10,2)%' OR m.definition LIKE N'%DECIMAL(12,2)%' OR m.definition LIKE N'%DECIMAL(18,2)%')) AS PESO_DECIMALS_LEFT
"@).Tables[0]
$result | Format-Table -AutoSize | Out-Host
$row = $result.Rows[0]
if ($row.MIGRATION_APPLIED -ne 1 -or $row.MONEY_COLUMNS -ne 4 -or $row.RATING_STILL_DECIMAL -ne 1 -or $row.CENTAVO_CHECKS -ne 4 -or $row.PROCEDURES_V213 -ne 5 -or $row.PESO_DECIMALS_LEFT -ne 0) {
    Write-Host "Something is not as expected - send the table above to Claude." -ForegroundColor Red
    exit 1
}

# a live test on your own data, inside ONE transaction that is always rolled back (nothing is kept):
#   1. an amount with more than 2 decimals is refused by each of the four CHECKs (error 547)
#   2. usp_AddService with a price of 650.505 keeps 650.51 (rounded to centavos, as before), stored as MONEY
#   3. (outside the transaction, read-only) usp_GetMonthlyReport still gives its four lists
Say "Live test (rolled back, nothing is kept)"
$live = (Invoke-Sql $Main @"
SET NOCOUNT ON;
DECLARE @svc INT, @bk INT, @bs INT, @pv INT, @pu INT, @cat INT, @newId INT,
        @svcRefused INT = NULL, @snapRefused INT = NULL, @feeRefused INT = NULL, @baseRefused INT = NULL,
        @added NVARCHAR(40) = NULL, @addedType SYSNAME = NULL, @err NVARCHAR(4000) = NULL;
BEGIN TRANSACTION;
BEGIN TRY
    SET @svc = (SELECT TOP (1) SERVICE_ID FROM dbo.SERVICES ORDER BY SERVICE_ID DESC);
    IF @svc IS NOT NULL
    BEGIN
        BEGIN TRY UPDATE dbo.SERVICES SET PRICE = PRICE + 0.005 WHERE SERVICE_ID = @svc; SET @svcRefused = 0; END TRY
        BEGIN CATCH SET @svcRefused = CASE WHEN ERROR_NUMBER() = 547 THEN 1 ELSE 0 END; END CATCH
    END
    SET @bs = (SELECT TOP (1) BOOKING_SERVICE_ID FROM dbo.BOOKING_SERVICES ORDER BY BOOKING_SERVICE_ID DESC);
    IF @bs IS NOT NULL
    BEGIN
        BEGIN TRY UPDATE dbo.BOOKING_SERVICES SET PRICE_SNAPSHOT = PRICE_SNAPSHOT + 0.005 WHERE BOOKING_SERVICE_ID = @bs; SET @snapRefused = 0; END TRY
        BEGIN CATCH SET @snapRefused = CASE WHEN ERROR_NUMBER() = 547 THEN 1 ELSE 0 END; END CATCH
    END
    SET @bk = (SELECT TOP (1) BOOKING_ID FROM dbo.BOOKINGS ORDER BY BOOKING_ID DESC);
    IF @bk IS NOT NULL
    BEGIN
        BEGIN TRY UPDATE dbo.BOOKINGS SET TOTAL_FEE = TOTAL_FEE + 0.005 WHERE BOOKING_ID = @bk; SET @feeRefused = 0; END TRY
        BEGIN CATCH SET @feeRefused = CASE WHEN ERROR_NUMBER() = 547 THEN 1 ELSE 0 END; END CATCH
    END
    SET @pv = (SELECT TOP (1) PROVIDER_ID FROM dbo.SERVICE_PROVIDERS WHERE BASE_FEE IS NOT NULL ORDER BY PROVIDER_ID DESC);
    IF @pv IS NOT NULL
    BEGIN
        BEGIN TRY UPDATE dbo.SERVICE_PROVIDERS SET BASE_FEE = BASE_FEE + 0.005 WHERE PROVIDER_ID = @pv; SET @baseRefused = 0; END TRY
        BEGIN CATCH SET @baseRefused = CASE WHEN ERROR_NUMBER() = 547 THEN 1 ELSE 0 END; END CATCH
    END

    SELECT TOP (1) @pu = sp.USER_ID
    FROM dbo.SERVICE_PROVIDERS sp JOIN dbo.USERS u ON u.USER_ID = sp.USER_ID
    WHERE sp.APPROVAL_STATUS = N'Approved' AND u.ACCOUNT_STATUS = N'Active'
    ORDER BY sp.PROVIDER_ID;
    SET @cat = (SELECT TOP (1) CATEGORY_ID FROM dbo.SERVICE_CATEGORIES WHERE IS_ACTIVE = 1 ORDER BY CATEGORY_ID);
    IF @pu IS NOT NULL AND @cat IS NOT NULL
    BEGIN
        EXEC dbo.usp_AddService @ProviderUserId = @pu, @CategoryId = @cat, @ServiceName = N'Live test v2.13 (rolled back)',
             @Description = NULL, @Price = 650.505, @DurationMinutes = 60, @NewServiceId = @newId OUTPUT;
        SELECT @added = CONVERT(NVARCHAR(40), PRICE, 2) FROM dbo.SERVICES WHERE SERVICE_ID = @newId;
        SET @addedType = (SELECT TYPE_NAME(system_type_id) FROM sys.columns WHERE object_id = OBJECT_ID(N'dbo.SERVICES') AND name = N'PRICE');
    END
END TRY
BEGIN CATCH
    SET @err = CONCAT(N'ERROR ', ERROR_NUMBER(), N': ', ERROR_MESSAGE());
END CATCH
IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
SELECT @svcRefused AS PRICE_REFUSED, @snapRefused AS SNAPSHOT_REFUSED, @feeRefused AS TOTAL_FEE_REFUSED, @baseRefused AS BASE_FEE_REFUSED,
       @added AS ADDED_SERVICE_PRICE, @addedType AS PRICE_TYPE, @err AS ERROR;
"@).Tables[0]
$live | Format-List | Out-Host
$l = $live.Rows[0]
$bad = $false
if ($l.ERROR -isnot [DBNull]) { $bad = $true }
foreach ($c in @("PRICE_REFUSED", "SNAPSHOT_REFUSED", "TOTAL_FEE_REFUSED", "BASE_FEE_REFUSED")) {
    if ($l[$c] -is [DBNull]) { Write-Host "($c skipped: no row to try it on)" }
    elseif ($l[$c] -ne 1) { $bad = $true }
}
if ($l.ADDED_SERVICE_PRICE -is [DBNull]) { Write-Host "(usp_AddService part skipped: no active, approved provider or no active category)" }
elseif ($l.ADDED_SERVICE_PRICE -ne "650.5100" -or $l.PRICE_TYPE -ne "money") { $bad = $true }

$now = Get-Date
$report = Invoke-Sql $Main "EXEC dbo.usp_GetMonthlyReport @Year = $($now.Year), @Month = $($now.Month);"
Write-Host "usp_GetMonthlyReport for $($now.ToString('MMMM yyyy')): $($report.Tables.Count) lists"
if ($report.Tables.Count -ne 4) { $bad = $true }

if ($bad) {
    Write-Host "The live test did not give the expected result - send the text above to Claude. (It was rolled back: nothing was kept.)" -ForegroundColor Red
    exit 1
}
Write-Host ""
Write-Host "DONE: $Main is on database v2.13 - every peso amount is MONEY (at most 2 decimals), every amount kept." -ForegroundColor Green
Write-Host "Next: dotnet run --project $Web, then add a service (e.g. 850.50) and book it; check the prices and totals."
