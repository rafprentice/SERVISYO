# Days off: up to 3 months ahead (no database change)

Before, a day-off request could only go **until December 31 of this year**. In December that left only a few days to
choose from. Now a provider can request days off **from tomorrow up to 3 months ahead**, and the window rolls with the
date. For example, on Dec 14, 2026 the last day is Mar 14, 2027; on Nov 30 it is Feb 28.

- One rule: `UnavailableDateRules.MonthsAhead = 3` and `LastAllowed(today) = today + 3 months`. The Request Day Off
  dialog (date boxes, browser check), the server check and an administrator's "extra day off" all use it.
- Messages: *"Apr 6, 2027 is more than 3 months ahead. You can request days off up to Mar 14, 2027."* (and the same for
  administrators).
- A request can cross the new year (Dec 30 – Jan 2).
- The January 1 clean-up (`UnavailableDatesResetService`) still deletes only dates **before** January 1. Days in the new
  year that were requested in December stay, with their request.
- Unchanged: 1 to 7 days per request, no same-day requests, one provider off per date, one waiting request at a time,
  and an administrator approves or rejects each request.
