# Administrator accounts and the monthly report types (database v2.15)

EF migration **AdminAccounts**, installed by `tools\add-admin-accounts.ps1`.

## 1. Register New Administrator (Admin → Users → + Register Admin)
- Only a signed-in, **Active** administrator can open the page or save it (`[Authorize(Roles = "Administrator")]` on
  `AdminUsersController`, and `AdminAccountService` checks the account again in the database). The public sign-up
  still makes only customers and service providers; there is no other way to create an administrator.
- The button is on **Admin → Users** (beside the Customers | Admins switch) and on the Admin Dashboard header.
- Fields and rules (the same on the page and on the server, so a request that skips the browser is refused too):
  - **Full Name**: required, letters and spaces only, first and last name (accented letters are letters). Saved as
    FIRST_NAME = the first word, LAST_NAME = the rest. v2.16: a middle initial between them is fine (*Ricardo M.
    Balsanilya*) and is saved as MIDDLE_NAME *"M."* (see `report-all-and-price-limit-notes.md`).
  - **Email Address**: required, the same email rule as sign-up, saved trimmed and in lower case, must not be in USERS
    (*"This email address is already registered."*).
  - **Password** / **Confirm Password**: 8+ characters with a letter and a number; they must match; each box has its
    own eye (`_PasswordToggle`, a `type="button"` that never sends the form).
- **Hot and cold**, like the customer and provider sign-up pages: the same jQuery unobtrusive validation. A box turns red
  with its message once you leave it with a mistake, and then turns back to normal the moment the text is right while
  you type. The email box also asks the server (`GET /admin/users/email-available`, `[Remote]`) whether the email is
  free, so *"This email address is already registered."* shows before you press Register.
- Saved: ROLE `Administrator` (the database's word for Admin; CK_USERS_ROLE allows Customer / Service Provider /
  Administrator), ACCOUNT_STATUS `Active`, CREATED_AT and LAST_ACTIVITY_AT = now (UTC), the password **hash** only
  (`IPasswordHasher`, the same as sign-up). The typed passwords are never sent back to the page.
- **System Logs**: `trg_Users_Audit` v2.15 writes the line when the signed-in user (SESSION_CONTEXT) is an administrator
  and the new account is an administrator:
  *"Admin {CurrentAdminName} registered a new Admin account: {NewAdminName} ({NewAdminEmail})."*
  with USER_ID = the current administrator, USER_ROLE `Administrator`, ACTION_TYPE `INSERT`, ENTITY_NAME `User`,
  ENTITY_ID = the new USER_ID. The trigger stays the one place that writes System Logs lines (no second copy in C#).

## 2. Users → Admins
- Lists every administrator account (name, email, registered, status). Your own row is marked **You**; its Suspend /
  Deactivate buttons are shown greyed out and the server refuses them too (*"You cannot suspend or deactivate your own
  administrator account."*), so nobody can lock themselves out.
- Suspend / Reactivate / Deactivate / Restore another administrator works like the customer list (same dialog, optional
  reason). The change is saved together with an **ADMIN_ACTIONS** row: TARGET_TYPE `ADMIN`, TARGET_ADMIN_ID = that
  account's USER_ID. A suspended or deactivated administrator is signed out the next time they open an admin page.

## 3. Database changes (v2.15)
| Object | Change |
|---|---|
| `ADMIN_ACTIONS.TARGET_ADMIN_ID` | new, `INT NULL`, FOREIGN KEY `FK_ADMIN_ACTIONS_USERS_TARGET_ADMIN_ID` → `USERS(USER_ID)` (never cascades), index `IX_ADMIN_ACTIONS_TARGET_ADMIN_ID` |
| `CK_ADMIN_ACTIONS_TARGET_TYPE` | allows `ADMIN` (five types) |
| `CK_ADMIN_ACTIONS_TARGET` | five branches: exactly one target column is filled, the one TARGET_TYPE names |
| `trg_Users_Audit` | v2.15: the INSERT line of a new administrator (above); every other line unchanged |

No new table. The design file (`docs/sql/DatabaseDesign-v2.sql`) is v2.15 with self-tests 52 (the log line) and 53
(the ADMIN target and its CHECK / FOREIGN KEY). Undoing the migration is refused while ADMIN rows exist (50199).

## 4. Export PDF Report (Admin Dashboard → Export PDF Report, `GET /admin/report?month=yyyy-MM&type=dashboard|summary|details`)
- Toolbar (not printed): **Month** list (`MMMM yyyy`, newest first, from this month in Cebu time down to January 2026
  or the first record) and **Report** list (Dashboard / Summary / Details; v2.16 adds **All**, the three in one
  document; later also **Matrix**, see `report-matrix-notes.md`). Changing either shows it at once; **Show**
  does the same. The header reads *"Monthly {Type} Report · {Month Year}"*.
- **Dashboard**: the 4 Sales & Earnings cards, top 5 categories with share bars, revenue of the last 6 months.
- **Summary**: financial summary, bookings by status with Total and Completion Rate, customers and providers (with new
  administrators this month).
- **Details** (landscape): every booking of the month (Booking #, date and time, customer, services and categories,
  provider, payment method and reference, amount, the 10% platform fee of a **paid** booking, status) with totals, and
  every account registered that month in Cebu time (name, role, email, date registered, status).
- Print: the table header repeats on every page, rows are never cut in half, the toolbar is hidden.
- Nothing is stored: every figure is calculated from the tables when the report is opened.

## Install (laptop)
1. Extract the zip in the repo root. The database must already be on v2.14 (`tools\add-provider-profile.ps1`).
2. `powershell -ExecutionPolicy Bypass -File tools\add-admin-accounts.ps1`. It looks at SERVISYO (read-only), builds and
   runs the tests, makes and checks the migration "AdminAccounts", makes a backup, asks for YES, updates, checks the
   column / FOREIGN KEY / index / CHECKs / trigger, and runs a live test inside a transaction that is always rolled back.
3. Optional: run `docs\sql\DatabaseDesign-v2.sql` on a COPY of SERVISYO for the self-test (53 tests).
4. Monster: `tools\make-monster-deploy.ps1`, then `docs\deploy-monster-notes.md`. Change the online
   `admin@servisyo.com` password first if it is still the development one.
