/* Provider > My Profile.
   1. Sends each form once (stops double-clicks) and puts the cursor on the first problem.
   2. "Request Profile Change" (database v2.8 name change, v2.14 profile change): opens the pop-up ONLY when the button
      is clicked (or when the server sent the form back with problems: data-open="true"), checks the obvious things
      before sending (the middle name is optional), and asks before a request is cancelled.
   3. Live: when an administrator answers (SignalR "nameChangeChanged", see live-bookings.js), the profile card, the
      name and business in the header and the locked boxes are fetched again. If the live connection is down, every
      30 seconds while a request waits.
   4. Change Password (database v2.14): the new password must have 8+ characters with a letter and a number, and the
      two new boxes must match. The eye buttons are password-toggle.js.
   The real checks happen on the server when a form is submitted. */
(function () {
    "use strict";

    var LETTERS = "A-Za-zÀ-ÖØ-öø-ÿ";       // the same letters as InputRules.Name
    var NAME = new RegExp("^(?=.*[" + LETTERS + "])[" + LETTERS + "\\s.'-]+$");
    var HAS_LETTER = new RegExp("[" + LETTERS + "]");
    var PHONE = /^(09[0-9]{9}|\+639[0-9]{9})$/;          // the same as InputRules.Phone
    var refreshWaiting = false;

    function clean(value) { return (value || "").trim().replace(/\s+/g, " "); }

    function ncDialog() { return document.getElementById("pf-nc-dialog"); }

    function openNameChange() {
        var dialog = ncDialog();
        if (!dialog || dialog.open || typeof dialog.showModal !== "function") return;
        dialog.showModal();
        var first = dialog.querySelector("[aria-invalid='true']") || dialog.querySelector("input");
        if (first) first.focus();
    }

    // ---- clicks (delegated: the name card can be redrawn live)
    document.addEventListener("click", function (event) {
        var opener = event.target.closest("#pf-nc-open");
        if (opener) {
            event.preventDefault();
            if (opener.getAttribute("aria-disabled") === "true") return;      // one request at a time (the title says why)
            openNameChange();
            return;
        }

        var closer = event.target.closest("[data-sv-close]");
        if (closer && closer.closest("dialog")) {
            event.preventDefault();
            closer.closest("dialog").close();
            return;
        }

        var dialog = event.target.closest("dialog");
        if (dialog && event.target === dialog) { dialog.close(); return; }      // a click on the dark backdrop

        var asks = event.target.closest("[data-confirm]");
        if (asks && !window.confirm(asks.getAttribute("data-confirm"))) event.preventDefault();
    });

    // ---- the name change form: the same rules as the server, so most mistakes are shown at once
    function showNcError(form, text) {
        var box = form.querySelector("[data-sv-nc-error]");
        if (!box) return;
        box.textContent = text;
        if (text) box.removeAttribute("hidden"); else box.setAttribute("hidden", "hidden");
    }

    document.addEventListener("submit", function (event) {
        var form = event.target;
        if (!form.matches || !form.matches("form[data-sv-nc-form]")) return;

        function value(name) { return form.elements[name] ? form.elements[name].value || "" : ""; }
        function current(name) { return form.getAttribute("data-current-" + name) || ""; }

        var first = clean(value("FirstName"));
        var middle = clean(value("MiddleName"));                 // optional (database v2.14)
        var last = clean(value("LastName"));
        var business = clean(value("BusinessName"));
        var phone = value("PhoneNumber").replace(/[\s\-.()]/g, "");
        var address = value("Address").trim();
        var feeText = value("BaseFee").trim();
        var fee = Number(feeText);
        var reason = value("Reason").trim();
        var savedPhone = current("phone").replace(/^\+63/, "0");
        var problem = "";

        if (!first || !last) problem = "Enter your first and last name.";
        else if (!NAME.test(first) || !NAME.test(last) || (middle && !NAME.test(middle))) problem = "Please enter a valid name containing letters only.";
        else if (middle && middle.length < 2) problem = "Middle name must be at least 2 characters.";
        else if (!business) problem = "Enter your business name.";
        else if (!HAS_LETTER.test(business)) problem = "The business name must contain letters.";
        else if (!phone) problem = "Enter your phone number.";
        else if (!PHONE.test(phone)) problem = "Enter an 11-digit mobile number like 09171234567 (or +639171234567), digits only.";
        else if (!address) problem = "Choose your business address.";
        else if (!feeText || !isFinite(fee) || fee < 1 || fee > 100000) problem = "Enter a base fee from 1 to 100,000 PHP.";
        else if (first === clean(current("first")) && middle === clean(current("middle")) && last === clean(current("last"))
                 && business === clean(current("business")) && phone.replace(/^\+63/, "0") === savedPhone
                 && address === current("address").trim() && current("fee") !== "" && Math.round(fee * 100) === Math.round(Number(current("fee")) * 100))
            problem = "Nothing was changed. Change at least one of the details before sending the request.";
        else if (!reason) problem = "Tell the administrator why these details should change (for example: married, a new phone number or a new address).";

        if (problem) {
            event.preventDefault();
            showNcError(form, problem);
            return;
        }
        showNcError(form, "");
    });

    // ---- Change Password (database v2.14): the same rules as the server (PasswordRules), shown before sending
    document.addEventListener("submit", function (event) {
        var form = event.target;
        if (!form.matches || !form.matches("form[data-sv-pw-form]")) return;

        var currentPw = form.elements.CurrentPassword.value || "";
        var newPw = form.elements.NewPassword.value || "";
        var confirmPw = form.elements.ConfirmPassword.value || "";
        var problem = "";
        if (!currentPw) problem = "Enter your current password.";
        else if (newPw.length < 8) problem = "The password must be at least 8 characters.";
        else if (!/[A-Za-z]/.test(newPw) || !/\d/.test(newPw)) problem = "Password must contain at least one letter and one number.";
        else if (newPw === currentPw) problem = "Choose a new password that is different from your current one.";
        else if (newPw !== confirmPw) problem = "The passwords do not match.";

        var box = form.querySelector("[data-sv-pw-error]");
        if (box) {
            box.textContent = problem;
            if (problem) box.removeAttribute("hidden"); else box.setAttribute("hidden", "hidden");
        }
        if (problem) event.preventDefault();
    });

    // ---- one submit only (registered after the checks above, which may stop the submit first)
    document.addEventListener("submit", function (event) {
        var form = event.target;
        if (!form.matches || !form.matches("form[data-sv-once]")) return;
        if (event.defaultPrevented) return;            // another check (e.g. base-fee.js) stopped this submit: stay editable
        if (form.getAttribute("data-busy")) { event.preventDefault(); return; }
        // not disabling the button here: a disabled submit button would not send its form values
        form.setAttribute("data-busy", "1");
        form.classList.add("is-busy");
    });

    // the server sent the Business Information form back with problems: jump to the first box that has one
    var firstBad = document.querySelector(".sv-pf__form [aria-invalid='true']");
    if (firstBad && typeof firstBad.focus === "function") firstBad.focus();

    // the server refused a name change request: show the pop-up again with the problems
    var dialogAtLoad = ncDialog();
    if (dialogAtLoad && dialogAtLoad.getAttribute("data-open") === "true") openNameChange();

    // coming back with the browser's Back button must not leave the forms locked
    window.addEventListener("pageshow", function (event) {
        if (!event.persisted) return;
        document.querySelectorAll("form[data-sv-once]").forEach(function (form) {
            form.removeAttribute("data-busy");
            form.classList.remove("is-busy");
        });
    });

    // ---- live: an administrator answered (or the provider changed it in another tab)
    function busy() { return !!document.querySelector("dialog[open], form[data-busy]"); }

    function refreshName() {
        var areas = document.querySelectorAll('[data-sv-namechange-live="true"][id]');
        var card = document.getElementById("pf-namechange");
        if (!areas.length || !card || !window.fetch || !window.DOMParser) return;
        if (busy()) { refreshWaiting = true; return; }          // never throw away what the provider is typing
        refreshWaiting = false;

        fetch(card.getAttribute("data-refresh-url") || window.location.pathname,
              { credentials: "same-origin", cache: "no-store", headers: { "X-Requested-With": "fetch" } })
            .then(function (response) { return response.ok && !response.redirected ? response.text() : null; })
            .then(function (html) {
                if (!html) return;
                if (busy()) { refreshWaiting = true; return; }
                var fresh = new DOMParser().parseFromString(html, "text/html");
                document.querySelectorAll('[data-sv-namechange-live="true"][id]').forEach(function (area) {
                    var next = fresh.getElementById(area.id);
                    if (!next || next.innerHTML === area.innerHTML) return;
                    area.innerHTML = next.innerHTML;
                    if (area.id === "pf-namechange") {
                        area.classList.remove("sv-live-flash");
                        void area.offsetWidth;                  // restart the highlight
                        area.classList.add("sv-live-flash");
                    }
                });
            })
            .catch(function () { });
    }

    document.addEventListener("sv:namechange-changed", refreshName);
    document.addEventListener("close", function (event) {
        if (event.target && event.target.id === "pf-nc-dialog" && refreshWaiting) refreshName();
    }, true);

    setInterval(function () {
        if (document.hidden || document.documentElement.getAttribute("data-sv-live-connected") === "true") return;
        if (!document.querySelector("#pf-namechange .is-pending")) return;      // only while a request waits
        refreshName();
    }, 30000);
})();

/* database v2.17: "Report this review" - one dialog for every review; the button says which review (its form address).
   The reason must be 10 - 500 characters (the server checks it again). */
(function () {
    "use strict";
    var dialog = document.getElementById("pf-report-dialog");
    var form = document.getElementById("pf-report-form");
    if (!dialog || !form || typeof dialog.showModal !== "function") return;
    var box = document.getElementById("pf-report-reason");
    var count = document.getElementById("pf-report-count");
    var err = document.getElementById("pf-report-err");
    var what = document.getElementById("pf-report-what");
    var min = parseInt(box.getAttribute("minlength"), 10) || 10;

    function problem() {
        var text = box.value.trim();
        if (!text) return "Please tell the administrator why you are reporting this review.";
        if (text.length < min) return "Please write at least " + min + " characters so the administrator understands the reason.";
        return "";
    }

    document.addEventListener("click", function (event) {
        var button = event.target.closest ? event.target.closest("[data-pf-report]") : null;
        if (button) {
            form.setAttribute("action", button.getAttribute("data-url"));
            what.textContent = "Review by " + button.getAttribute("data-who") + " (" + button.getAttribute("data-rating") +
                " of 5 stars). Tell the administrator what is wrong with it.";
            box.value = "";
            count.textContent = "0";
            err.hidden = true;
            box.removeAttribute("aria-invalid");
            dialog.showModal();
            box.focus();
            return;
        }
        if (event.target.closest && event.target.closest("[data-pf-report-cancel]")) dialog.close();
    });

    box.addEventListener("input", function () {
        count.textContent = String(box.value.length);
        if (!err.hidden && !problem()) { err.hidden = true; box.removeAttribute("aria-invalid"); }
    });

    form.addEventListener("submit", function (event) {
        var text = problem();
        if (text) {
            event.preventDefault();
            err.textContent = text;
            err.hidden = false;
            box.setAttribute("aria-invalid", "true");
            box.focus();
            return;
        }
        form.querySelector("button[type=submit]").disabled = true;      // no double submit
    });
})();

