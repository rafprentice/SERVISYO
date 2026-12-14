/* Live booking updates (SignalR).
   When one of the signed-in user's bookings changes (a request, a quotation, a payment, a start, a completion...),
   the server sends "bookingChanged" to that user's open pages. This script then:
     - asks the bell for its new number;
     - on pages marked data-sv-live="on" (dashboards, My Bookings, Booking Requests): fetches the same page again and
       swaps the main area, so the progress meter, badges and buttons are redrawn by the server with all its checks;
     - elsewhere (or while the user is typing): shows a small "updated" note with a Refresh link.
   Nothing here changes data: the message only says "something changed, look again". */
(function () {
    "use strict";
    if (!window.signalR || !window.fetch || !window.DOMParser) return;    // old browser or CDN blocked: the page still works, just not live

    var script = document.currentScript;
    var hubUrl = (script && script.getAttribute("data-hub")) || "/hubs/bookings";
    var timer = null;
    var pending = null;

    function region() { return document.querySelector('[data-sv-live="on"]'); }

    // Don't throw away something the user is in the middle of (typing, a confirm box, a form being sent).
    function busy(area) {
        if (area.querySelector("[data-busy]")) return true;
        if (area.querySelector("dialog[open]")) return true;           // e.g. the "Approve & Pay" window is open
        var active = document.activeElement;
        return !!(active && area.contains(active) && /^(INPUT|TEXTAREA|SELECT)$/.test(active.tagName));
    }

    function note(change) {
        var box = document.getElementById("sv-live-note");
        if (!box) {
            box = document.createElement("div");
            box.id = "sv-live-note";
            box.className = "sv-live-note";
            box.setAttribute("role", "status");
            document.body.appendChild(box);
        }
        box.innerHTML = "";
        var text = document.createElement("span");
        text.textContent = change && change.providerId ? "A provider updated their details."
            : change && change.bookingId ? "Booking #" + change.bookingId + " was updated." : "Your bookings were updated.";
        var link = document.createElement("a");
        link.href = window.location.href;
        link.textContent = "Refresh";
        var close = document.createElement("button");
        close.type = "button";
        close.setAttribute("aria-label", "Dismiss");
        close.textContent = "×";
        close.addEventListener("click", function () { box.remove(); });
        box.appendChild(text);
        box.appendChild(link);
        box.appendChild(close);
    }

    function refresh(change) {
        document.dispatchEvent(new CustomEvent("sv:notifications-refresh"));

        var area = region();
        if (!area) { note(change); return; }
        if (busy(area)) { note(change); return; }

        fetch(window.location.href, { credentials: "same-origin", cache: "no-store", headers: { "X-Requested-With": "XMLHttpRequest" } })
            .then(function (response) {
                // signed out, suspended, or sent somewhere else: let the normal page handle it on the next click
                if (!response.ok || response.redirected) return null;
                return response.text();
            })
            .then(function (html) {
                if (!html) { note(change); return; }
                var fresh = new DOMParser().parseFromString(html, "text/html").querySelector('[data-sv-live="on"]');
                var current = region();
                if (!fresh || !current || busy(current)) { note(change); return; }

                current.innerHTML = fresh.innerHTML;
                current.classList.remove("sv-live-flash");
                void current.offsetWidth;                // restart the highlight animation
                current.classList.add("sv-live-flash");
                var old = document.getElementById("sv-live-note");
                if (old) old.remove();
            })
            .catch(function () { note(change); });
    }

    // database v2.12: booking-start.js asks for a quiet redraw when a booking's start window opens, turns late or
    // closes (nothing was pushed: only the time passed). While the user is busy it waits and asks again later.
    window.svLiveRefresh = function () {
        var area = region();
        if (!area || busy(area)) return false;
        refresh({ bookingId: "" });
        return true;
    };

    var connection = new signalR.HubConnectionBuilder()
        .withUrl(hubUrl)
        .withAutomaticReconnect()
        .configureLogging(signalR.LogLevel.Warning)
        .build();

    connection.on("bookingChanged", function (change) {
        // several changes close together (e.g. two tabs) -> one refresh
        pending = change || { bookingId: "" };
        clearTimeout(timer);
        timer = setTimeout(function () { refresh(pending); }, 300);
    });

    // ---- chat messages: keep the sidebar "Messages" badge right on every page
    function setMessageBadge(total) {
        document.querySelectorAll("[data-sv-msg-badge]").forEach(function (b) {
            var n = Math.max(0, parseInt(total, 10) || 0);
            b.textContent = n > 99 ? "99+" : String(n);
            if (n > 0) b.removeAttribute("hidden"); else b.setAttribute("hidden", "hidden");
        });
    }

    connection.on("ReceiveMessage", function (data) {
        setMessageBadge(data && data.unreadTotal);
        // the Messages page fetches the new message straight away (and marks it read if that chat is open)
        document.dispatchEvent(new CustomEvent("sv:message-received", { detail: data || {} }));
    });

    connection.on("MessagesRead", function (data) { setMessageBadge(data && data.unreadTotal); });

    // ---- day-off requests (database v2.7): a provider asked, cancelled, or an administrator answered.
    // The bell asks for its news again, and the page's own script (admin-approval.js / provider-availability.js)
    // fetches the Days Off list again when it shows the provider in { providerId }.
    connection.on("dayOffChanged", function (data) {
        document.dispatchEvent(new CustomEvent("sv:notifications-refresh"));
        document.dispatchEvent(new CustomEvent("sv:dayoff-changed", { detail: data || {} }));
    });

    // ---- name change requests (database v2.8): a provider asked or cancelled, or an administrator answered.
    // The bell asks again; admin-approval.js (dashboard, Name Changes) and provider-profile.js (My Profile) fetch
    // their part of the page again.
    connection.on("nameChangeChanged", function (data) {
        document.dispatchEvent(new CustomEvent("sv:notifications-refresh"));
        document.dispatchEvent(new CustomEvent("sv:namechange-changed", { detail: data || {} }));
    });

    // ---- provider details (name, base fee, services, prices, times, rating, approved / suspended) changed.
    // The message says only WHICH provider ({ providerId, what }). Then:
    //   - areas marked data-sv-provider-live="*" (Find Services results) or listing that id are fetched again and
    //     swapped, unless the user is busy in them;
    //   - a live page (customer dashboard, My Bookings) that shows that provider (data-sv-provider="id") is redrawn;
    //   - other scripts hear "sv:provider-changed" (book-provider.js updates the booking page itself).
    var providerTimer = null;
    var providerIds = {};

    function followsProvider(area, ids) {
        var list = (area.getAttribute("data-sv-provider-live") || "").split(/\s+/);
        if (list.indexOf("*") >= 0) return true;
        return Object.keys(ids).some(function (id) { return list.indexOf(id) >= 0; });
    }

    function showsProvider(root, ids) {
        return Object.keys(ids).some(function (id) { return !!root.querySelector('[data-sv-provider="' + id + '"]'); });
    }

    function refreshProviders(ids, catchUp) {
        var areas = Array.prototype.filter.call(document.querySelectorAll("[data-sv-provider-live][id]"),
            function (a) { return catchUp || followsProvider(a, ids); });
        var live = region();
        // (after a reconnect the live page is already redrawn by the booking catch-up)
        if (live && !catchUp && showsProvider(live, ids)) refresh({ providerId: Object.keys(ids)[0] || "?" });
        if (!areas.length) return;

        fetch(window.location.href, { credentials: "same-origin", cache: "no-store", headers: { "X-Requested-With": "XMLHttpRequest" } })
            .then(function (response) { return response.ok && !response.redirected ? response.text() : null; })
            .then(function (html) {
                if (!html) return;
                var fresh = new DOMParser().parseFromString(html, "text/html");
                areas.forEach(function (area) {
                    var next = fresh.getElementById(area.id);
                    if (!next || next.innerHTML === area.innerHTML) return;
                    if (busy(area)) { note({ providerId: "?" }); return; }
                    area.innerHTML = next.innerHTML;
                    area.classList.remove("sv-live-flash");
                    void area.offsetWidth;                  // restart the highlight
                    area.classList.add("sv-live-flash");
                });
            })
            .catch(function () { });
    }

    connection.on("providerChanged", function (data) {
        data = data || {};
        document.dispatchEvent(new CustomEvent("sv:provider-changed", { detail: data }));
        if (data.providerId) providerIds[String(data.providerId)] = true;
        clearTimeout(providerTimer);
        providerTimer = setTimeout(function () {         // several saves close together -> one refresh
            var ids = providerIds;
            providerIds = {};
            refreshProviders(ids, false);
        }, 400);
    });

    // other scripts check this before they fall back to asking the server every 30 seconds
    function connected(on) { document.documentElement.setAttribute("data-sv-live-connected", on ? "true" : "false"); }
    connection.onreconnecting(function () { connected(false); });
    connection.onclose(function () { connected(false); });

    // after a lost connection, catch up once (something may have changed while we were away)
    connection.onreconnected(function () {
        connected(true);
        refresh({ bookingId: "" });
        document.dispatchEvent(new CustomEvent("sv:dayoff-changed", { detail: {} }));
        document.dispatchEvent(new CustomEvent("sv:namechange-changed", { detail: {} }));
        document.dispatchEvent(new CustomEvent("sv:provider-changed", { detail: {} }));
        refreshProviders({}, true);
    });

    function start() {
        connection.start()
            .then(function () { connected(true); })
            .catch(function () { setTimeout(start, 10000); });   // server asleep / offline: try again later
    }
    start();
})();
