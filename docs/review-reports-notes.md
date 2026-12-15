# Report this review (database v2.17) and the Summary donut

EF migration **ReviewReports**, installed by `tools\add-review-reports.ps1`. Install v2.16 (**ServicePriceLimit**)
first.

## Report this review
- **Where:** Provider → **My Profile → Reviews**. Every visible review has **"Report this review"**. The list now shows
  the provider's 10 newest reviews (was 3), so older ones can be reported too.
- **The dialog:** the provider must give a reason of **10 – 500 characters**. The dialog checks it, and the server
  checks it again.
- **What happens on submit** (`ReviewReportService`, one serializable transaction):
  - the review becomes **Flagged**;
  - the reason and time are saved in `REVIEWS.FLAG_REASON` and `REVIEWS.FLAGGED_AT`;
  - the provider's rating is worked out again from the **Visible** reviews only. That is the existing rule
    (`trg_Reviews_RatingSync` does the same in the database), so a reported review does not count while it waits;
  - customers' open pages get the new rating live (`providerChanged` / `rating`).
- **Who can report:** only an approved, **active** provider, and only for **their own visible** review. Another
  provider's review → "not found". A hidden review → refused.
- **One report per review:** the provider still sees the review, marked *"Reported · waiting for an administrator"*
  (or *"… an administrator decided to keep this review"*), with no button. It cannot be reported again, even after
  the admin keeps it.
- **Admin → Reviews → Flagged:** shows the review with *"Reported by {provider} on {date}"* and the reason. The admin
  uses **Keep Review** (→ Visible, counts again) or **Hide Review** (→ Hidden), the same moderation as before. The
  reason stays on the review as the record.
- **Audit:** `trg_Reviews_Audit` writes "… updated Review #n: status 'Visible' -> 'Flagged'." like any status change.

## Database v2.17
| | |
|---|---|
| `REVIEWS.FLAG_REASON` | NVARCHAR(500) NULL: why the provider reported it |
| `REVIEWS.FLAGGED_AT` | DATETIME2 NULL: when (UTC) |
| `CK_REVIEWS_FLAG` | a report is all or nothing: a reason that is not blank AND its time, or neither |

Who reported it is not stored, because it is always the provider of the review's booking (rule 2). No procedure or
trigger changes. Reviews that were already Flagged before v2.17 stay as they are, without a reason. The design file has
self-tests 56 – 57.

## Summary report: Bookings by Status donut
Under the Summary tables there is now a donut:
- one slice per status that has bookings, in a fixed colour per status;
- the total in the middle;
- a legend with every status, its count and its share, so nothing depends on colour alone;
- an empty month says so instead of drawing an empty ring;
- it prints in the PDF. Nothing is stored.

## Install (laptop)
```powershell
powershell -ExecutionPolicy Bypass -File tools\add-review-reports.ps1
```
The script checks, builds and tests, creates the migration and checks that it holds only the two columns and the CHECK.
It backs up the database (`SERVISYO-before-v2.17-*.bak`), asks for **YES**, updates, then runs a rolled-back live test
(a report flags a review and lowers its provider's review count; a reason without a time is refused).
