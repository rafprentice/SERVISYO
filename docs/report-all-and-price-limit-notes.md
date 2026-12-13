# The All report, a middle initial for new administrators, and the 100,000 price limit (database v2.16)

EF migration **ServicePriceLimit**, installed by `tools\add-service-price-limit.ps1` (after v2.15 **AdminAccounts**).
Only part 3 changes the database; parts 1 and 2 are website changes.

## 1. Export PDF Report → Report: **All (Dashboard + Summary + Details)**
- `GET /admin/report?month=yyyy-MM&type=all`. The header reads *"Monthly Combined Report · {Month Year}"*.
- One document with the three reports one after the other, each starting on a new page and labelled
  *"Part 1 of 3 · Dashboard"*, *"Part 2 of 3 · Summary"*, *"Part 3 of 3 · Details"*. The note and footer print once, at
  the end.
- Paper: Dashboard and Summary print in portrait, Details in landscape (CSS named page `@page wide`; Chrome and Edge
  honour it). Printing Details on its own is landscape as before.
- Nothing is stored; the same queries as the three single reports (`AdminReportService`, `ReportTypes.Shows*`).

## 2. + Register Admin: Full Name may have a middle initial
- Accepted: *Ricardo M. Balsanilya*, *Ricardo M Balsanilya*, *Juan Carlos M. Dela Cruz*. Refused: *Ricardo M.Balsanilya*
  (no space after the dot), *Ricardo Balsanilya M.* and *M. Ricardo Balsanilya* (the initial goes between the first and
  last names), *Ricardo MA. Balsanilya* (one letter), two initials.
- Saved (`AdminAccountRules.SplitFullName`): FIRST_NAME = the words before the initial, MIDDLE_NAME = the initial in
  capitals with a dot (*"M."*), LAST_NAME = the words after it. Without an initial it is as before: FIRST_NAME = the
  first word, LAST_NAME = the rest, MIDDLE_NAME empty.
- The same rule on the page (live, hot and cold) and on the server. USERS.MIDDLE_NAME has no CHECK constraint, and
  `trg_Users_Audit` already writes the middle name: *"Admin Admin Servisyo registered a new Admin account: Ricardo M.
  Balsanilya (ricardo@example.com)."*
- The customer and provider sign-up pages have their own Middle Name box and are unchanged.

## 3. A service price is at most ₱100,000 (database v2.16)
- Website: Add New Service and Edit Service refuse more than 100,000 (`ServiceRules.MaxPrice`,
  *"The price can be at most ₱100,000.00."*). Before, the limit was 99,999,999.99.
- The boxes cannot hold more: `max="100000"`, and typing or pasting past it is undone at once (the box keeps the last good
  value) with the note under it (`provider-services.js`, `data-sv-price-cap`). The base fee boxes (provider sign-up and
  My Profile) do the same (`base-fee.js`); the base fee was already limited to 1 - 100,000 on the server.
- Database: `usp_AddService` v2.16 refuses `@Price > 100000` with THROW 50124 *"Enter a price more than 0, up to
  100,000."* (the v2.14 rules stay: more than 0, at least the base fee, one name per category). The migration changes
  only this procedure: no table, column or CHECK changes.
- A service already priced above 100,000 keeps its price (nothing is changed or deleted). The install script lists such
  services (INFO). Editing one asks for a price of 100,000 or less.

## Install (laptop)
v2.15 must already be installed. Then, in the repo folder:

```powershell
powershell -ExecutionPolicy Bypass -File tools\add-service-price-limit.ps1
```

It checks, builds and tests, creates the migration, backs up the database (`SERVISYO-before-v2.16-*.bak`), asks for
**YES**, updates the database, and tests `usp_AddService` live (100,000 is added, 100,000.01 is refused; both rolled
back). The design file's self-test now has 55 tests (54 and 55 are the new price checks).

## Undo
`dotnet ef database update AdminAccounts --project src\Servisyo.Web` puts the v2.14 `usp_AddService` back (the
migration's Down). The website changes go back with the previous commit.
