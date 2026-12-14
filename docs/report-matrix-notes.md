# Export PDF Report: the enhanced Dashboard and the Matrix report (no database change)

Website only (after database v2.16). Every number is worked out when the report opens; nothing is stored (rule 2).
`AdminReportService` gathers the rows, `ReportMatrices` (Services/AdminReportMatrices.cs) builds the tables, and
`Views/AdminReports/Summary.cshtml` prints them.

## Report list
Dashboard / Summary / Details / **Matrix** / **All (Dashboard + Summary + Details + Matrix)**.
`GET /admin/report?month=yyyy-MM&type=matrix` → *"Monthly Matrix Report · December 2026"*. Matrix prints in landscape.
All prints the four parts ("Part 1 of 4" … "Part 4 of 4"); the Details and Matrix pages are landscape.

## Dashboard
- **Sales & Earnings** cards (as before) and a second row, **Bookings & Customers**: Total Bookings, Completion Rate,
  Cancellation Rate, New Customers.
- Under every card: **"vs last month"**, for example *"▲ 21.7% vs Nov"*, *"▼ 50.0 pts vs Nov"*, *"= same as Nov"*,
  *"▲ new (0 in Nov)"*. Amounts and counts change in per cent and rates in percentage points. Green means good news and
  red means bad news (a rising cancellation rate is red). The arrow and the words say it too.
- Completion and cancellation rates are both out of the **finished** bookings (completed, cancelled or rejected), so
  completion + cancellation + rejection = 100%. Summary shows the cancellation rate as well.
- **Top 5 Providers**: the month's providers with the most bookings (every status), then the most paid revenue, then
  by name. Columns: bookings, completed, paid revenue, rating (★ 4.8 (23), or "No reviews yet").
- **Revenue — Last 6 Months**: a line chart (paid revenue per month) above the existing table. It labels the latest
  month and the highest month. Hover a point for its month, amount and paid bookings.
- In print the cards now stay 4 across (the phone layout applies to screens only).

## Matrix report
Each cell shows the count on top and the paid revenue under it. Every row and column has a total, and an empty cell
shows "–". Cells are shaded light → dark by their count, each table against its own biggest cell.

| Matrix | Rows | Columns | Count |
|---|---|---|---|
| Category × Month | every category booked in the 6 months (most first) | the last 6 months | times booked (each booked service) |
| Category × Status | every category booked in the month | Pending, Accepted, In Progress, Completed, Cancelled, Rejected | times booked |
| Day × Time (busy hours) | Monday … Sunday | Morning (before 11 AM), Noon (11 AM – 1 PM), Afternoon (1 – 5 PM), Evening (5 PM on) | bookings |
| Provider × Month | the 10 busiest providers of the 6 months, then "Other providers" | the last 6 months | bookings |

- **Revenue** is always from **paid** bookings. The category tables use each booked service's price (a booking can
  have services in several categories); the others use the booking's total fee. A booking's total fee is the sum of its
  services' prices, so each month's revenue adds up the same in every table and in the Dashboard trend.
- "Times booked" counts every booked service whatever its status, the same as the Dashboard's In-Demand Services.
- Day and time are the service's own date and start time (Cebu time).

## Checked
- Tests: `AdminReportMatrixTests` cover the changes, the slots, the shading, one full scenario through every table, the
  "Other providers" row, and the view.
- Printed in Chrome to PDF with sample data: Dashboard 2 pages (portrait), Matrix 3 pages (landscape), All 8 pages.
