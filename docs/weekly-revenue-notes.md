# Weekly Revenue (provider dashboard)

The provider dashboard has a fifth number card, **Weekly Revenue**, next to New Requests, Upcoming, In Progress and
Avg Rating. It uses the same white card, border, padding and bold primary-colour number as the other four.

| | |
|---|---|
| Amount | the sum of `BOOKINGS.TOTAL_FEE` (what the customer pays) |
| Which bookings | this provider's bookings with `STATUS = 'Completed'` whose `COMPLETED_AT` is in the current week. Cash jobs count as soon as they are completed, before "Confirm Cash" |
| The week | Monday 12:00:00 AM up to Sunday 11:59:59 PM, Philippine time (UTC+8). `COMPLETED_AT` is UTC, so the app looks from Sunday 16:00 UTC (included) up to the next Sunday 16:00 UTC (not included) |
| Format | `₱0`, `₱2,900`, `₱650.50` (`ServiceFormat.Peso`) |
| Subtitle | *Resets Sunday, 11:59 PM* |

## The reset
Nothing is stored and nothing is deleted. The total is worked out every time the page is drawn (rule 2: don't
store what can be calculated). At Monday 12:00 AM the week changes, so the total is `₱0` until a job is completed in
the new week. Old bookings stay exactly as they were: Recent Booking Requests, Bookings, reports and reviews still
show them.

An open dashboard redraws itself at the reset: the card says how many seconds are left (`data-week-reset-in`, counted
by the server), and `wwwroot/js/provider-dashboard.js` asks for a fresh copy of the page once they have passed. It
checks every 5 seconds, so a laptop that slept through midnight is also right when it wakes up. When a job is
completed, the dashboard already redraws itself (live updates), so the new total appears at once.

Bookings completed before database v2.11 have no `COMPLETED_AT`, so they are not in any week.

## Layout
`sv-metrics sv-metrics--5`: 5 cards in a row from 1200 px wide, 2 per row below that, 1 per row on phones (520 px and
less). On a narrow card a long amount shrinks a little to fit (hover shows it in full). The admin dashboard keeps its
own 4-card row.

## Files
`Helpers/RevenueWeek.cs` (the week), `Services/ProviderDashboardService.cs` (the sum), `ViewModels/ProviderDashboardViewModels.cs`,
`Views/Dashboard/Provider.cshtml`, `wwwroot/css/portal.css`, `wwwroot/js/provider-dashboard.js`,
`tests/Servisyo.Tests/WeeklyRevenueTests.cs`.
