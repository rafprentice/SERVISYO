# Every peso amount is MONEY (database v2.13, "MoneyColumns")

The ERD shows prices as MONEY; the database had `DECIMAL(10,2)`. From v2.13 they agree: every column that holds
pesos is `MONEY`, and no procedure keeps a peso amount in a `DECIMAL`.

| Table | Column | Before | After | CHECK (v2.13) |
|---|---|---|---|---|
| `SERVICES` | `PRICE` | DECIMAL(10,2) NOT NULL | **MONEY** NOT NULL | `CK_SERVICES_PRICE`: 0 or more, at most 2 decimals |
| `BOOKING_SERVICES` | `PRICE_SNAPSHOT` | DECIMAL(10,2) NOT NULL | **MONEY** NOT NULL | `CK_BOOKING_SERVICES_PRICE` (new): the same |
| `BOOKINGS` | `TOTAL_FEE` | DECIMAL(10,2) NOT NULL | **MONEY** NOT NULL | `CK_BOOKINGS_FEE`: the same |
| `SERVICE_PROVIDERS` | `BASE_FEE` | DECIMAL(10,2) NULL | **MONEY** NULL | `CK_PROVIDERS_COUNTS`: the same (and `REVIEW_COUNT` 0 or more, as before) |

**Not money, so still DECIMAL:** `AVG_RATING` DECIMAL(2,1) (a rating from 0.0 to 5.0), and in the monthly report
`@PlatformFeePercent` DECIMAL(5,2) and the share percentage DECIMAL(5,1).

## Why the CHECKs say "at most 2 decimals"
`DECIMAL(10,2)` kept 2 decimal places by itself. `MONEY` keeps 4 (₱650.5050 would be possible from SSMS). A peso
amount has centavos only, so each CHECK also requires `amount = ROUND(amount, 2)`: the database keeps that rule
itself, whatever program writes the row.

The two procedures that take a typed amount round it to centavos first, exactly as their old `DECIMAL(12,2)`
parameters did: `usp_AddService` with `@Price = 850.505` keeps **850.51**, `usp_RegisterProvider` with
`@BaseFee = 1500.555` keeps **1500.56**. The website already checks "at most 2 decimals" before it saves.

## The fees
`TOTAL_FEE` is the sum of the booked services' prices (`PRICE_SNAPSHOT`), so it is MONEY like them: an INT fee would
drop the centavos (₱650.50 + ₱200 = ₱850.50, not ₱850). `BASE_FEE` is MONEY for the same reason.

## The procedures (only the money types change)
| Procedure | Before | After |
|---|---|---|
| `usp_RegisterProvider` | `@BaseFee DECIMAL(12,2)` | `@BaseFee MONEY` + rounded to centavos |
| `usp_AddService` | `@Price DECIMAL(12,2)` | `@Price MONEY` + rounded to centavos |
| `usp_CreateBooking` | `@Chosen ... PRICE DECIMAL(10,2)`, `@Total DECIMAL(10,2)` | MONEY |
| `usp_ApproveAndPay` | `@Fee DECIMAL(10,2)` | MONEY |
| `usp_GetMonthlyReport` | `@Revenue`, `@Fees` DECIMAL(18,2) | MONEY |

Their comment starts with *SERVISYO-DB-V2 (v2.13: peso amounts are MONEY)*. The texts are made in
`Data/MoneyColumnsSql.cs` from the current ones (not copied by hand); a test checks that the current ones are the
same as in `docs/sql/DatabaseDesign-v2.sql`. Views that read the four tables (`vw_BookingOverview` shows
`TOTAL_FEE`) are refreshed, so they show MONEY too.

The audit triggers already wrote amounts with `CAST(... AS MONEY)` (*"PHP 1,500.00"*): nothing changes there.

## The app
C# keeps `decimal`: it is the type that maps to SQL `MONEY` (`ServisyoDbContext`: every `decimal` is `money`, except
`AVG_RATING`). Sign-up sends the base fee as `SqlDbType.Money`. Pages look the same (₱650, ₱850.50).

A known limit of MONEY: multiplying or dividing two MONEY values can round. SERVISYO only adds prices up (a booking
total, a report total); the report's platform fee is MONEY × a DECIMAL percentage, which is worked out in DECIMAL.

## Install (laptop)
1. Extract the zip in the repo root. The database must already be on v2.12 (`tools\add-start-window.ps1`).
2. `powershell -ExecutionPolicy Bypass -File tools\add-money-columns.ps1`. It first looks at your SERVISYO (read-only):
   the four columns must be `decimal(10,2)`, and nothing else may use them. Then it builds and runs the tests, makes
   and checks the migration "MoneyColumns", writes down every amount (rows, total, checksum), makes a backup, asks for
   YES, updates, checks that every amount is the same as before, and runs a live test inside a transaction that is
   always rolled back (4-decimal amounts refused; `usp_AddService` with 650.505 keeps 650.51; the monthly report runs).
   The amounts are compared right after the update, before the other checks.
3. Monster: `tools\make-monster-deploy.ps1`, then `docs\sql\check-monster-before-deploy.sql` (its v2.13 part checks the
   same things read-only) must end with READY. Follow `docs\deploy-monster-notes.md`.

## Good to know: fn_DayOfWeek and the design file's table list
`DatabaseDesign-v2.sql` begins with PART 1, every table as a **comment** (reference only). Until v2.13 no `GO` came
after it, so running the design file saved that comment as part of the first function, `fn_DayOfWeek` (its code was
right; its saved text also held the old list, `BASE_FEE DECIMAL(10,2) ...`). The design file now has a `GO` there.
`tools\add-money-columns.ps1` finds a function saved that way and, after a separate YES, saves it again from its own
`CREATE OR ALTER` statement: the same code, without the comment. Then the check "no peso DECIMAL left" is 0.

## The design file (v2.13)
`docs/sql/DatabaseDesign-v2.sql` is **v2.13**: the four columns are `MONEY` in PART 1 with their CHECKs (the same text
as the EF model), the five procedures in PART 4 are exactly what the migration installs, PART 0 needs the
"MoneyColumns" migration, and the self-test has **test 46**: the columns are MONEY, a 4-decimal amount is refused
(547), `usp_AddService` keeps 850.505 as 850.51, a booking of 650.00 + 850.51 totals 1,500.51 (MONEY), and
`usp_RegisterProvider` keeps a base fee of 1500.555 as 1500.56. Run it on a **copy** of the database (as always);
the last message should say *all 46 tests passed*.

## Not changed (yet)
The ERD still shows `DECIMAL(10,2)`; it can be redrawn with MONEY so the ERD, the design file and the database match.
