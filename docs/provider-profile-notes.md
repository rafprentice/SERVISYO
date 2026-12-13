# Provider improvements (database v2.14, "ProviderProfileRequests")

Four changes, one database update (`tools\add-provider-profile.ps1`).

## 1. Registration: optional middle name, base fee more than 0
- **Middle name (optional)** on the provider form (the customer form already allowed it). When one is typed it must
  be letters only and at least 2 characters (`InputRules`, `AuthService.CheckCommon`).
- `usp_RegisterProvider` v2.14: no more *"Please enter your middle name."*; a middle name that is given has 2+ characters.
- **Base fee**: required, **1 to 100,000 PHP** (`BaseFeeRules`), saved as MONEY with centavos. The procedure said
  0 to 1,000,000 before; now it says *"Enter a base fee from 1 to 100,000."* like the website.

## 2. Add New Service: one name per category, a price from the base fee up
| Rule | Website (`ProviderOfferingsService`) | Database |
|---|---|---|
| Same provider + same name + **same category** = refused | *"You already have a service with this name under this category."* | `UX_SERVICES_PROVIDER_CATEGORY_NAME` UNIQUE (PROVIDER_ID, CATEGORY_ID, SERVICE_NAME); `usp_AddService` 50126 |
| Same name in **another** category | allowed | allowed |
| Capital letters / extra spaces | "pipe   REPAIR" = "Pipe Repair" | case-insensitive collation; the procedure counts inner spaces once |
| Price 0 or negative | *"The price must be more than ₱0."* | `usp_AddService` 50124 |
| Price below the base fee | *"The price must be at least your base fee (₱500.00)."* | `usp_AddService` 50124, the same words |

- The Add dialog's price box starts at the base fee (`min`) and says *"At least your base fee (₱500.00)."*
- **Existing services are not changed.** A price saved before v2.14 that is below the base fee (or 0) stays; the
  website checks the base fee only when the price is **changed** (Edit Service). Renaming such a service is fine.
- `CK_SERVICES_PRICE` stays `>= 0` (older rows stay valid); the app and the procedure refuse 0 for new prices.
- The new index also serves the PROVIDER_ID foreign key, so EF drops the old `IX_SERVICES_PROVIDER_ID`.
- If two people save the same name at the same moment, the index refuses the second and the form shows the same message.

## 3. Request Name Change → Request Profile Change
The provider's My Profile card **Locked Profile Details** lists the saved name, business name, phone number, address
and base fee. **Request Profile Change** opens a form filled with those values:

| Field | Rule |
|---|---|
| First / Last name | required, letters only, at most 100 |
| Middle name | optional; letters only, 2+ characters when given |
| Business name | required, with letters, at most 155 |
| Phone number | Philippine mobile `09XXXXXXXXX` or `+639XXXXXXXXX` (saved as 09...) |
| Address | one of the Cebu City addresses of the registration form (an older saved address may be kept) |
| Base fee | 1 to 100,000 PHP |
| Reason | required, at most 255 |

At least one value must be different (*"Nothing was changed..."*). One waiting request per provider (as before).
**About / Bio** is not part of the request: the provider still edits it directly.

**Database:** `PROVIDER_NAME_CHANGE_REQUESTS` keeps the name it had, plus `BUSINESS_NAME`, `PHONE_NUMBER`, `ADDRESS`,
`BASE_FEE` (only the NEW values; the current ones stay in USERS / SERVICE_PROVIDERS). CHECK
`CK_PROVIDER_NAME_CHANGE_REQUESTS_PROFILE`: all four filled (base fee 1 to 100,000, centavos) or all four empty (a
name-only request sent before v2.14, which still works as before). The table name stays, so nothing else moves.

**Administrator (Admin → Profile Changes):** each changed field as *old → new*, worked out from the saved profile
while the request waits (nothing copied). A higher base fee shows a warning when active services are priced below it.
**Approve** saves every value where it lives; the audit triggers write one SYSTEM_LOGS line per changed field
(`trg_Users_Audit`: names, phone; `trg_Providers_Audit`: business name, address, base fee), and the ADMIN_ACTIONS reason
lists each field, old to new. **Reject** changes nothing.

**Bells (`usp_GetNotifications` v2.14):** the administrator sees *"... asks to change their profile details. Open
Profile Changes to approve or reject it."*; the provider sees *"Your profile change request was approved. Your profile
now shows the new details."* (or *not approved*). Name-only requests keep their old texts.

## 4. Change Password on the provider's My Profile
Current password, New password, Confirm new password, each with its own eye (`_PasswordToggle`, `password-toggle.js`).
The server checks the current password against the saved hash (`IPasswordHasher`), the new one with `PasswordRules`
(8+ characters, a letter and a number), that it differs from the current one and that the two new boxes match. Only
the new hash is saved; `trg_Users_Audit` writes *"Service Provider ... updated User #N: password changed."* (never the
password). The typed passwords are never sent back to the page.

## Install (laptop)
1. Extract the zip in the repo root. The database must already be on v2.13 (`tools\add-money-columns.ps1`).
2. `powershell -ExecutionPolicy Bypass -File tools\add-provider-profile.ps1`. It first looks at SERVISYO (read-only):
   a provider with the same service name twice in one category stops it, with the list (rename one in My Services, then
   run it again). Then it builds and runs the tests, makes and checks the migration "ProviderProfileRequests", makes a
   backup, asks for YES, updates, checks the columns / CHECK / index / procedures, and runs a live test inside
   transactions that are always rolled back.
3. Optional: run `docs\sql\DatabaseDesign-v2.sql` on a COPY of SERVISYO for the self-test (51 tests).
4. Monster: `tools\make-monster-deploy.ps1`, then `docs\deploy-monster-notes.md`.
