/* SERVISYO - READ-ONLY check of an online (MonsterASP) database BEFORE importing deploy-latest.sql.
   It changes nothing in your tables (it only fills a list in memory, @out).

   Run it the same way as deploy-latest.sql (Databases > your database > Import), or in SSMS (see the Messages tab),
   then send the messages to Claude.
     FIX  ...  stops the update: fix it first
     INFO ...  only for you to know: what the update will change
   The last line says READY or NOT READY.

   It checks the same things the update steps check, for every step the database does not have yet:
     v2.1 ProfileCleanup  every phone number must become 09XXXXXXXXX, names at most 100 characters
     v2.2 AdminTargets    every admin log row must point to something that still exists
     v2.3 DerivedData     every payment must be convertible
     v2.5 OneDayOffPerDate only one provider may be off on any date
     v2.6 MaxJobsPerDay20 (INFO) providers above 20 jobs a day become 20
     v2.10 AuditStandard  SYSTEM_LOGS may only have INSERT / UPDATE / DELETE / LOGIN lines (v2.9 REPORT lines are removed),
                          and no object made by someone else may have one of the new audit names
   v2.7 DayOffRequests and v2.8 NameChangeRequests only add new (empty) tables, v2.9 InactiveAccounts only adds
   two USERS columns (filled from the sign-in log), and v2.11 BookingCompletionProof only adds three empty BOOKINGS
   columns: there is nothing to check for them.
     v2.12 StartWindow    (INFO) accepted, paid bookings already more than 2 hours past their time: after the update the
                          website cancels them as provider no-shows (a test e-wallet payment is marked Refunded)
     v2.13 MoneyColumns   PRICE, PRICE_SNAPSHOT, TOTAL_FEE and BASE_FEE become MONEY: nothing else may use those columns
                          (another CHECK, an index, hand-made statistics, a calculated column, a schema-bound object),
                          and every amount must be 0 or more with at most 2 decimals
     v2.14 ProviderProfileRequests  one service name per provider per category (a new UNIQUE index): no provider may
                          have the same service name twice in one category; (INFO) older prices below the base fee stay
     v2.15 AdminAccounts  the new ADMIN_ACTIONS FOREIGN KEY and index names must be free; (INFO) the administrators you
                          have (only an active administrator can register another one)
     v2.16 ServicePriceLimit  (INFO) services priced above 100,000 keep their price; a new or changed one is at most 100,000
     v2.17 ReviewReports  the new REVIEWS column and CHECK names must be free; (INFO) reviews already Flagged */
SET NOCOUNT ON;
DECLARE @out TABLE (SEQ INT IDENTITY(1, 1) PRIMARY KEY, KIND NVARCHAR(4) NOT NULL, LINE NVARCHAR(1000) NOT NULL);

DECLARE @last NVARCHAR(150) = (SELECT TOP (1) MigrationId FROM dbo.__EFMigrationsHistory ORDER BY MigrationId DESC);
INSERT @out (KIND, LINE) VALUES (N'INFO', N'Database ' + DB_NAME() + N'. Last update step it has: ' + ISNULL(@last, N'(none)') + N'.');

-- ------------------------------------------------------------------ v2.1 ProfileCleanup
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]ProfileCleanup')
BEGIN
    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.1 phone: USER_ID ', u.USER_ID, N' (', u.[ROLE], N', ', u.FIRST_NAME, N' ', u.LAST_NAME,
                          N') has the phone number "', u.PHONE_NUMBER, N'", which is not a mobile number 09XXXXXXXXX.')
    FROM dbo.USERS u
    CROSS APPLY (SELECT NULLIF(REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(LTRIM(RTRIM(u.PHONE_NUMBER)), N' ', N''), N'-', N''), N'.', N''), N'(', N''), N')', N''), N'') AS S) a
    CROSS APPLY (SELECT CASE WHEN LEFT(a.S, 3) = N'+63' THEN N'0' + SUBSTRING(a.S, 4, 50)
                             WHEN LEFT(a.S, 2) = N'63' AND LEN(a.S) = 12 THEN N'0' + SUBSTRING(a.S, 3, 50)
                             WHEN LEFT(a.S, 1) = N'9' AND LEN(a.S) = 10 THEN N'0' + a.S
                             ELSE a.S END AS P) x
    WHERE x.P IS NOT NULL AND (LEN(x.P) <> 11 OR x.P NOT LIKE N'09[0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9][0-9]')
    ORDER BY u.USER_ID;

    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.1 name: USER_ID ', USER_ID, N' has a first, middle or last name longer than 100 characters.')
    FROM dbo.USERS
    WHERE LEN(FIRST_NAME) > 100 OR LEN(LAST_NAME) > 100 OR LEN(ISNULL(MIDDLE_NAME, N'')) > 100
    ORDER BY USER_ID;
END

-- ------------------------------------------------------------------ v2.2 AdminTargets (old columns: read with EXEC)
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]AdminTargets')
    INSERT @out (KIND, LINE) EXEC (N'
    SELECT N''FIX'', CONCAT(N''v2.2 admin log: ACTION_ID '', a.ACTION_ID, N'' points to '', a.TARGET_TYPE, N'' '', a.TARGET_ID,
                          N'', which no longer exists (or is both a customer and a provider).'')
    FROM dbo.ADMIN_ACTIONS a
    LEFT JOIN dbo.CUSTOMERS c           ON a.TARGET_TYPE = N''USER''             AND c.USER_ID = a.TARGET_ID
    LEFT JOIN dbo.SERVICE_PROVIDERS p   ON a.TARGET_TYPE = N''USER''             AND p.USER_ID = a.TARGET_ID
    LEFT JOIN dbo.SERVICE_PROVIDERS sp  ON a.TARGET_TYPE = N''SERVICE_PROVIDER'' AND sp.PROVIDER_ID = a.TARGET_ID
    LEFT JOIN dbo.REVIEWS r             ON a.TARGET_TYPE = N''REVIEW''           AND r.REVIEW_ID = a.TARGET_ID
    LEFT JOIN dbo.SERVICE_CATEGORIES sc ON a.TARGET_TYPE = N''CATEGORY''         AND sc.CATEGORY_ID = a.TARGET_ID
    WHERE NOT (   (a.TARGET_TYPE = N''USER'' AND c.CUSTOMER_ID IS NOT NULL AND p.PROVIDER_ID IS NULL)
               OR (a.TARGET_TYPE = N''USER'' AND p.PROVIDER_ID IS NOT NULL AND c.CUSTOMER_ID IS NULL)
               OR (a.TARGET_TYPE = N''SERVICE_PROVIDER'' AND sp.PROVIDER_ID IS NOT NULL)
               OR (a.TARGET_TYPE = N''REVIEW'' AND r.REVIEW_ID IS NOT NULL)
               OR (a.TARGET_TYPE = N''CATEGORY'' AND sc.CATEGORY_ID IS NOT NULL))
    ORDER BY a.ACTION_ID;');

-- ------------------------------------------------------------------ v2.3 DerivedData (old columns and tables: read with EXEC)
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]DerivedData')
    INSERT @out (KIND, LINE) EXEC (N'
    SELECT N''FIX'', CONCAT(N''v2.3 payment: PAYMENT_ID '', x.PAYMENT_ID, N'' (booking '', x.BOOKING_ID, N''): '', x.PROBLEM, N''.'')
    FROM (
        SELECT p.PAYMENT_ID, p.BOOKING_ID,
               CASE
                   WHEN p.PAYMENT_METHOD NOT IN (N''CashOnCompletion'', N''MockEWallet'')
                     OR (p.PAYMENT_METHOD = N''MockEWallet'' AND p.TRANSACTION_REFERENCE NOT LIKE N''GCASH-%'' AND p.TRANSACTION_REFERENCE NOT LIKE N''MAYA-%'')
                       THEN N''the payment method is unknown''
                   WHEN p.AMOUNT <> b.TOTAL_FEE
                       THEN N''the amount is not the booking''''s TOTAL_FEE''
                   WHEN p.PAYMENT_METHOD = N''CashOnCompletion'' AND cash.PAYMENT_ID IS NULL
                       THEN N''a cash payment without its CASH_PAYMENT_DETAILS row''
                   WHEN p.PAYMENT_METHOD = N''CashOnCompletion''
                        AND cash.IS_COLLECTED_BY_PROVIDER <> CASE WHEN p.PAYMENT_STATUS = N''Paid'' THEN 1 ELSE 0 END
                       THEN N''"collected" does not match the payment status''
               END AS PROBLEM
        FROM dbo.PAYMENTS p
        JOIN dbo.BOOKINGS b ON b.BOOKING_ID = p.BOOKING_ID
        LEFT JOIN dbo.CASH_PAYMENT_DETAILS cash ON cash.PAYMENT_ID = p.PAYMENT_ID
    ) x
    WHERE x.PROBLEM IS NOT NULL
    ORDER BY x.PAYMENT_ID;');
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]DerivedData')
    INSERT @out (KIND, LINE) EXEC (N'
    SELECT N''INFO'', CONCAT(N''v2.3 converts '', (SELECT COUNT(*) FROM dbo.PAYMENTS), N'' payment(s) into PAYMENTS_DTL and removes the tables ''
        + N''NOTIFICATIONS ('', (SELECT COUNT(*) FROM dbo.NOTIFICATIONS), N'' rows, now calculated), ''
        + N''EMAIL_OTPS ('', (SELECT COUNT(*) FROM dbo.EMAIL_OTPS), N'' rows, temporary codes), ''
        + N''BOOKING_REPORTS ('', (SELECT COUNT(*) FROM dbo.BOOKING_REPORTS), N'' rows, never filled by the app) and ''
        + N''CASH_PAYMENT_DETAILS ('', (SELECT COUNT(*) FROM dbo.CASH_PAYMENT_DETAILS), N'' rows, now calculated). Keep your BAK backup.'');');

-- ------------------------------------------------------------------ v2.5 OneDayOffPerDate
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]OneDayOffPerDate')
    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.5 day off: ', CONVERT(CHAR(10), d.UNAVAILABLE_DATE, 120), N' is off for PROVIDER_ID ', d.PROVIDER_ID,
                          N' (', u.FIRST_NAME, N' ', u.LAST_NAME, N'), UNAVAILABLE_ID ', d.UNAVAILABLE_ID,
                          N'. Only one provider may keep this date: remove it for the others.')
    FROM dbo.PROVIDER_UNAVAILABLE_DATES d
    JOIN dbo.SERVICE_PROVIDERS p ON p.PROVIDER_ID = d.PROVIDER_ID
    JOIN dbo.USERS u ON u.USER_ID = p.USER_ID
    WHERE d.UNAVAILABLE_DATE IN (SELECT UNAVAILABLE_DATE FROM dbo.PROVIDER_UNAVAILABLE_DATES GROUP BY UNAVAILABLE_DATE HAVING COUNT(*) > 1)
    ORDER BY d.UNAVAILABLE_DATE, d.UNAVAILABLE_ID;

-- ------------------------------------------------------------------ v2.6 MaxJobsPerDay20 (information only)
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]MaxJobsPerDay20')
    INSERT @out (KIND, LINE)
    SELECT N'INFO', CONCAT(N'v2.6: PROVIDER_ID ', p.PROVIDER_ID, N' (', u.FIRST_NAME, N' ', u.LAST_NAME, N') accepts ', p.MAX_JOBS_PER_DAY,
                           N' jobs a day; the update sets it to 20.')
    FROM dbo.SERVICE_PROVIDERS p
    JOIN dbo.USERS u ON u.USER_ID = p.USER_ID
    WHERE p.MAX_JOBS_PER_DAY > 20
    ORDER BY p.PROVIDER_ID;

-- ------------------------------------------------------------------ v2.10 AuditStandard
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]AuditStandard')
BEGIN
    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.10 system logs: ', COUNT(*), N' line(s) have ACTION_TYPE "', ACTION_TYPE,
                          N'", but only INSERT, UPDATE, DELETE and LOGIN are allowed. Send this line to Claude.')
    FROM dbo.SYSTEM_LOGS
    WHERE ACTION_TYPE NOT IN (N'INSERT', N'UPDATE', N'DELETE', N'LOGIN', N'REPORT')
    GROUP BY ACTION_TYPE;

    INSERT @out (KIND, LINE)
    SELECT N'INFO', CONCAT(N'v2.10 removes ', COUNT(*), N' REPORT line(s) of the v2.9 inactive-account report; the admin dashboard shows that number live now.')
    FROM dbo.SYSTEM_LOGS
    WHERE ACTION_TYPE = N'REPORT'
    HAVING COUNT(*) > 0;

    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.10 name taken: ', o.name, N' (', o.type_desc, N') already exists and was not made by SERVISYO. Rename or drop it first.')
    FROM sys.objects o
    WHERE o.schema_id = SCHEMA_ID(N'dbo')
      AND o.name IN (N'fn_AuditValue', N'fn_AuditActor', N'trg_Users_Audit', N'trg_Customers_Audit', N'trg_Providers_Audit', N'trg_Services_Audit',
                     N'trg_Bookings_Audit', N'trg_PaymentsDtl_Audit', N'trg_Reviews_Audit', N'trg_UnavailableDates_Audit', N'trg_DayOffRequests_Audit',
                     N'trg_NameChangeRequests_Audit')
      AND ISNULL(OBJECT_DEFINITION(o.object_id), N'') NOT LIKE N'%SERVISYO-DB-V2%'
      AND NOT (o.name IN (N'trg_Users_Audit', N'trg_Bookings_Audit', N'trg_Services_Audit')
               AND ISNULL(OBJECT_DEFINITION(o.object_id), N'') LIKE N'%servisyo[_]user[_]id%')
    ORDER BY o.name;
END

-- ------------------------------------------------------------------ v2.12 StartWindow
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]StartWindow')
    INSERT @out (KIND, LINE)
    SELECT N'INFO', CONCAT(N'v2.12: ', COUNT(*), N' accepted booking(s) with a payment are already more than 2 hours past their scheduled time ',
                           N'without a start. About a minute after the new website starts, it cancels them as provider no-shows ',
                           N'(test e-wallet payments are marked Refunded; System Logs records each one).')
    FROM dbo.BOOKINGS b
    WHERE b.STATUS = N'Accepted' AND EXISTS (SELECT 1 FROM dbo.PAYMENTS_DTL p WHERE p.BOOKING_ID = b.BOOKING_ID)
      AND DATEDIFF(MINUTE, CAST(b.BOOKING_DATE AS DATETIME) + CAST(b.BOOKING_TIME AS DATETIME), DATEADD(HOUR, 8, SYSUTCDATETIME())) > 121
    HAVING COUNT(*) > 0;

-- ------------------------------------------------------------------ v2.13 MoneyColumns
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]MoneyColumns')
BEGIN
    DECLARE @money TABLE (T SYSNAME, C SYSNAME, OBJ INT, COL INT);
    INSERT @money
    SELECT c.T, c.C, OBJECT_ID(N'dbo.' + c.T), COLUMNPROPERTY(OBJECT_ID(N'dbo.' + c.T), c.C, 'ColumnId')
    FROM (VALUES (N'SERVICES', N'PRICE'), (N'BOOKING_SERVICES', N'PRICE_SNAPSHOT'), (N'BOOKINGS', N'TOTAL_FEE'),
                 (N'SERVICE_PROVIDERS', N'BASE_FEE')) c (T, C);

    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.13: ', k.T, N'.', k.C, N' is ', ISNULL(TYPE_NAME(sc.system_type_id), N'missing'),
                          N', expected decimal(10,2). Send this line to Claude.')
    FROM @money k
    LEFT JOIN sys.columns sc ON sc.object_id = k.OBJ AND sc.column_id = k.COL
    WHERE sc.column_id IS NULL OR NOT (sc.system_type_id = TYPE_ID(N'decimal') AND sc.[precision] = 10 AND sc.[scale] = 2);

    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.13: ', x.WHAT, N' uses ', k.T, N'.', k.C, N' and would block the change to MONEY. Send this line to Claude.')
    FROM @money k
    CROSS APPLY (
        SELECT CONCAT(N'CHECK ', cc.name) AS WHAT FROM sys.check_constraints cc
        WHERE cc.parent_object_id = k.OBJ AND cc.definition LIKE N'%[[]' + k.C + N']%'
          AND cc.name NOT IN (N'CK_SERVICES_PRICE', N'CK_BOOKINGS_FEE', N'CK_PROVIDERS_COUNTS', N'CK_BOOKING_SERVICES_PRICE')
        UNION ALL
        SELECT CONCAT(N'INDEX ', i.name) FROM sys.index_columns ic
        JOIN sys.indexes i ON i.object_id = ic.object_id AND i.index_id = ic.index_id
        WHERE ic.object_id = k.OBJ AND ic.column_id = k.COL
        UNION ALL
        SELECT CONCAT(N'STATISTICS ', s.name) FROM sys.stats s
        JOIN sys.stats_columns sc ON sc.object_id = s.object_id AND sc.stats_id = s.stats_id
        WHERE s.user_created = 1 AND sc.object_id = k.OBJ AND sc.column_id = k.COL
        UNION ALL
        SELECT CONCAT(N'CALCULATED COLUMN ', cc.name) FROM sys.computed_columns cc
        WHERE cc.object_id = k.OBJ AND cc.definition LIKE N'%[[]' + k.C + N']%'
        UNION ALL
        SELECT CONCAT(N'SCHEMA-BOUND ', OBJECT_NAME(d.referencing_id)) FROM sys.sql_expression_dependencies d
        JOIN sys.sql_modules m ON m.object_id = d.referencing_id   -- views and functions only: SQL Server also lists every CHECK here
        WHERE d.referenced_id = k.OBJ AND d.referenced_minor_id = k.COL AND d.is_schema_bound_reference = 1 AND m.is_schema_bound = 1
        UNION ALL
        SELECT CONCAT(N'DEFAULT ', dc.name) FROM sys.default_constraints dc
        WHERE dc.parent_object_id = k.OBJ AND dc.parent_column_id = k.COL) x;

    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.13: ', SUM(n), N' amount(s) are negative or have more than 2 decimals; the new CHECKs refuse them. Send this line to Claude.')
    FROM (SELECT COUNT(*) AS n FROM dbo.SERVICES WHERE PRICE < 0 OR PRICE <> ROUND(PRICE, 2)
          UNION ALL SELECT COUNT(*) FROM dbo.BOOKING_SERVICES WHERE PRICE_SNAPSHOT < 0 OR PRICE_SNAPSHOT <> ROUND(PRICE_SNAPSHOT, 2)
          UNION ALL SELECT COUNT(*) FROM dbo.BOOKINGS WHERE TOTAL_FEE < 0 OR TOTAL_FEE <> ROUND(TOTAL_FEE, 2)
          UNION ALL SELECT COUNT(*) FROM dbo.SERVICE_PROVIDERS WHERE BASE_FEE < 0 OR BASE_FEE <> ROUND(BASE_FEE, 2)) a
    HAVING SUM(n) > 0;

    INSERT @out (KIND, LINE)
    VALUES (N'INFO', N'v2.13: PRICE, PRICE_SNAPSHOT, TOTAL_FEE and BASE_FEE become MONEY. No amount changes (650.00 stays 650.00).');
END

-- ------------------------------------------------------------------ v2.14 ProviderProfileRequests
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]ProviderProfileRequests')
BEGIN
    -- the same grouping the UNIQUE index UX_SERVICES_PROVIDER_CATEGORY_NAME uses (the database's case-insensitive compare)
    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.14 services: PROVIDER_ID ', s.PROVIDER_ID, N' (', MIN(sp.BUSINESS_NAME), N') has ', COUNT(*),
                          N' services named "', MIN(s.SERVICE_NAME), N'" in CATEGORY_ID ', s.CATEGORY_ID, N' (SERVICE_ID ', MIN(s.SERVICE_ID),
                          N' and ', MAX(s.SERVICE_ID), CASE WHEN COUNT(*) > 2 THEN N' and more' ELSE N'' END,
                          N'). Only one name per category is allowed now: rename or move the others (My Services > Edit Service), then check again.')
    FROM dbo.SERVICES s
    JOIN dbo.SERVICE_PROVIDERS sp ON sp.PROVIDER_ID = s.PROVIDER_ID
    GROUP BY s.PROVIDER_ID, s.CATEGORY_ID, s.SERVICE_NAME
    HAVING COUNT(*) > 1;

    INSERT @out (KIND, LINE)
    SELECT N'INFO', CONCAT(N'v2.14: ', COUNT(*), N' service(s) are priced at 0 or below their provider''s base fee. They keep their prices; ',
                           N'a new or changed price must reach the base fee.')
    FROM dbo.SERVICES s
    JOIN dbo.SERVICE_PROVIDERS sp ON sp.PROVIDER_ID = s.PROVIDER_ID
    WHERE s.PRICE <= 0 OR s.PRICE < ISNULL(sp.BASE_FEE, 0)
    HAVING COUNT(*) > 0;

    INSERT @out (KIND, LINE)
    VALUES (N'INFO', N'v2.14: PROVIDER_NAME_CHANGE_REQUESTS gets four empty columns (business name, phone, address, base fee) and a CHECK; SERVICES gets UX_SERVICES_PROVIDER_CATEGORY_NAME.');
END

-- ------------------------------------------------------------------ v2.15 AdminAccounts
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]AdminAccounts')
BEGIN
    -- the two new names must not be used by something else
    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.15: the name ', o.name, N' is already used by ', o.type_desc, N' on ', OBJECT_NAME(o.parent_object_id),
                          N'. Send this line to Claude; the update would stop on it.')
    FROM sys.objects o
    WHERE o.name = N'FK_ADMIN_ACTIONS_USERS_TARGET_ADMIN_ID';
    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.15: the index name ', i.name, N' is already used on ', OBJECT_NAME(i.object_id),
                          N'. Send this line to Claude; the update would stop on it.')
    FROM sys.indexes i
    WHERE i.name = N'IX_ADMIN_ACTIONS_TARGET_ADMIN_ID';

    INSERT @out (KIND, LINE)
    SELECT N'INFO', CONCAT(N'v2.15: ', COUNT(*), N' administrator account(s), ', SUM(CASE WHEN ACCOUNT_STATUS = N'Active' THEN 1 ELSE 0 END),
                           N' active. Only an active administrator can use Users > + Register Admin.')
    FROM dbo.USERS
    WHERE ROLE = N'Administrator';

    INSERT @out (KIND, LINE)
    VALUES (N'INFO', N'v2.15: ADMIN_ACTIONS gets an empty column TARGET_ADMIN_ID (FOREIGN KEY to USERS, index) and the ADMIN target in its two CHECKs; trg_Users_Audit gets the "registered a new Admin account" line.');
END

-- ------------------------------------------------------------------ v2.16 ServicePriceLimit
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]ServicePriceLimit')
BEGIN
    INSERT @out (KIND, LINE)
    SELECT N'INFO', CONCAT(N'v2.16: ', COUNT(*), N' service(s) are priced over 100,000. They keep their price; a new or changed price must be 100,000 or less.')
    FROM dbo.SERVICES
    WHERE PRICE > 100000
    HAVING COUNT(*) > 0;

    INSERT @out (KIND, LINE)
    VALUES (N'INFO', N'v2.16: only usp_AddService changes (a price is at most 100,000); no table or column changes.');
END

-- ------------------------------------------------------------------ v2.17 ReviewReports
IF NOT EXISTS (SELECT 1 FROM dbo.__EFMigrationsHistory WHERE MigrationId LIKE N'%[_]ReviewReports')
BEGIN
    INSERT @out (KIND, LINE)
    SELECT N'FIX', CONCAT(N'v2.17: the name ', x.NAME, N' is already used in this database. Send this line to Claude.')
    FROM (SELECT N'REVIEWS.' + c.name AS NAME FROM sys.columns c
          WHERE c.object_id = OBJECT_ID(N'dbo.REVIEWS') AND c.name IN (N'FLAG_REASON', N'FLAGGED_AT')
          UNION ALL
          SELECT o.name FROM sys.objects o WHERE o.name = N'CK_REVIEWS_FLAG') x;

    INSERT @out (KIND, LINE)
    SELECT N'INFO', CONCAT(N'v2.17: ', COUNT(*), N' review(s) are already Flagged. They stay as they are, with no reason (only new reports have one).')
    FROM dbo.REVIEWS
    WHERE STATUS = N'Flagged'
    HAVING COUNT(*) > 0;

    INSERT @out (KIND, LINE)
    VALUES (N'INFO', N'v2.17: REVIEWS gets two empty columns FLAG_REASON and FLAGGED_AT and the CHECK CK_REVIEWS_FLAG (a provider''s report of a review).');
END

-- ------------------------------------------------------------------ the report
DECLARE @fix INT = (SELECT COUNT(*) FROM @out WHERE KIND = N'FIX');
INSERT @out (KIND, LINE)
SELECT N'', CASE WHEN @fix = 0 THEN N'READY: nothing blocks the update. Import deploy-latest.sql (Stop the website first).'
                 ELSE CONCAT(N'NOT READY: ', @fix, N' thing(s) to fix first (the FIX lines). Nothing was changed.') END;

DECLARE @seq INT = (SELECT MIN(SEQ) FROM @out), @line NVARCHAR(1010);
WHILE @seq IS NOT NULL
BEGIN
    SELECT @line = CASE WHEN KIND = N'' THEN LINE ELSE KIND + N'  ' + LINE END FROM @out WHERE SEQ = @seq;
    PRINT @line;
    SET @seq = (SELECT MIN(SEQ) FROM @out WHERE SEQ > @seq);
END
