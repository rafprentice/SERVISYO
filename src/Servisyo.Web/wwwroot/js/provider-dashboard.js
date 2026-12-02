/* Provider dashboard: the "Weekly Revenue" card starts again from ₱0 at Monday 12:00 AM (Philippine time).
   The server says how many seconds are left (data-week-reset-in). When they have passed, the dashboard is drawn again
   by the server (live-bookings.js, or a reload when that script is not running), which then adds up only the new
   week's Completed bookings. Nothing is deleted. The seconds come from the server, so a phone with a wrong clock does
   not matter; checking every 5 seconds (instead of one long timer) also works after a laptop wakes from sleep.
   Listens on the whole page, so it keeps working after live-bookings.js redraws the cards. */
(function () {
    "use strict";
    if (window.__svWeekReset) return;
    window.__svWeekReset = true;

    function userIsBusy() {
        if (document.querySelector("dialog[open], [data-busy]")) return true;
        var active = document.activeElement;
        return !!(active && /^(INPUT|TEXTAREA|SELECT)$/.test(active.tagName));
    }

    function redraw() {
        if (typeof window.svLiveRefresh === "function" && window.svLiveRefresh()) return;
        if (!userIsBusy()) window.location.reload();
    }

    function check() {
        var now = Date.now();
        var card = document.querySelector("[data-week-reset-in]");
        if (!card) return;
        // counted from when this card was drawn (a redrawn card gets a fresh number from the server)
        if (!card.__svDue) card.__svDue = now + (parseInt(card.getAttribute("data-week-reset-in"), 10) || 0) * 1000 + 2000;
        if (card.__svDue > now) return;
        card.__svDue = now + 30000;   // not again for 30 seconds if the redraw has to wait
        redraw();
    }

    check();
    setInterval(check, 5000);
})();
