# Live provider details (no database change)

When something customers can see about a provider changes, the customers' open pages update by themselves. Nobody has
to reload. It uses the same SignalR connection as the live bookings (`/hubs/bookings`).

## What sends the message
The server sends `providerChanged` `{ providerId, what }` to every signed-in page, only after a **successful** save
(a refused save sends nothing). The message names only the provider and the kind of change. Each page then asks the
server for its own fresh copy, with all the usual checks.

| Who does what | what |
|---|---|
| Provider saves My Profile (email, description) or changes / removes the profile photo | `profile` |
| Admin **approves** a profile change request (names, business name, phone, address, **base fee**) | `profile` |
| Provider adds a service, turns one on / off, or edits one (name, category, description, **price**) | `services` |
| Provider saves the weekly hours, or removes an approved day off; admin gives an extra day off or approves / rejects a day-off request | `availability` |
| Admin approves or rejects an application, or suspends / deactivates / reactivates / restores a provider | `status` |
| Customer leaves a review; admin hides / shows / flags a review | `rating` |

Code: `Services/ProviderLiveUpdates.cs` (`IProviderLiveUpdates`, `ProviderChange`), called from the nine controllers.

## What updates on the pages
- **Find Services** (customer): the results (`#fs-results`, every card's name, business, rating, description, services
  and base fee) are fetched again and swapped. The search box and category chips are not touched. A provider who is
  approved, suspended or reactivated appears or disappears straight away.
- **Book Provider** (customer, for that provider only): the name, business, rating, notice days, service list and
  prices are updated in place. **The customer's ticked services, chosen date, time and typed text stay.** The total and
  the free times are worked out again. A note says what happened:
  - *"This provider just updated a service you chose. The price and total shown are now current."*
  - *"A service you chose is no longer offered and was taken off your request."*
  - *"This provider is not taking bookings right now, so this request can't be sent."* (suspended, deactivated or no
    services left; the Send button is switched off)
  The server checks everything again when the request is sent, so a missed message can never book an old price.
- **Customer dashboard / My Bookings**: redrawn when they show that provider (`data-sv-provider`).
- **Provider → My Services**: when an admin approves a profile change, the hint *"At least your base fee (₱…)"* and the
  Add Service box's minimum update. My Profile already updated itself since v2.8.
- If the connection drops, the page looks again once when it reconnects.

## Checked
- Tests: `ProviderLiveUpdatesTests` (what is sent and to whom, finding the provider, every controller call, the page
  hooks).
- End to end on the running site with a real SignalR client signed in as a customer (12 checks). The customer heard
  `profile` when the provider saved the description, `services` when a price changed, and `status` when an admin
  suspended and reactivated the provider. Nothing was sent for a refused price.
- In a simulated browser with the site's own scripts (19 checks):
  - Find Services swapped its results.
  - On Book Provider the tick, date and typed text stayed, the price and total became ₱750, the note showed, and a
    suspension switched Send off.
  - The My Services hint went from ₱500 to ₱800.
  - A dashboard redraws only when it shows that provider.
