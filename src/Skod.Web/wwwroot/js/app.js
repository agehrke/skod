// Skod client glue: service worker, busy indicator and error toasts for htmx requests.
(function () {
    "use strict";

    if ("serviceWorker" in navigator) {
        navigator.serviceWorker.register("/sw.js").catch(function () { /* PWA is optional */ });
    }

    var pending = 0;
    function setBusy(delta) {
        pending = Math.max(0, pending + delta);
        document.body.classList.toggle("busy", pending > 0);
    }

    var toastTimer;
    function toast(text) {
        var el = document.getElementById("toast");
        if (!el) return;
        el.textContent = text;
        el.hidden = false;
        clearTimeout(toastTimer);
        toastTimer = setTimeout(function () { el.hidden = true; }, 4000);
    }

    document.addEventListener("htmx:beforeRequest", function () { setBusy(1); });
    document.addEventListener("htmx:afterRequest", function () { setBusy(-1); });
    document.addEventListener("htmx:sendError", function () { toast("You seem to be offline. Try again."); });
    document.addEventListener("htmx:responseError", function (e) {
        var status = e.detail.xhr ? e.detail.xhr.status : 0;
        toast(status === 400 ? "That form expired. Reload the page and try again." : "Something went wrong (" + status + "). Try again.");
    });

    // Keep the selected day visible in the horizontal day strip.
    function revealSelectedDay() {
        var sel = document.querySelector(".days .day.selected");
        if (sel && sel.scrollIntoView) sel.scrollIntoView({ block: "nearest", inline: "center" });
    }
    document.addEventListener("DOMContentLoaded", revealSelectedDay);
    document.addEventListener("htmx:afterSettle", revealSelectedDay);

    // Coming back to the app after a while: refresh so capacities and bookings aren't stale.
    var hiddenAt = 0;
    document.addEventListener("visibilitychange", function () {
        if (document.visibilityState === "hidden") { hiddenAt = Date.now(); return; }
        if (hiddenAt && Date.now() - hiddenAt > 5 * 60 * 1000 && !document.querySelector(".confirm")) location.reload();
    });
})();
