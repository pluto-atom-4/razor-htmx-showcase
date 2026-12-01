// htmx 2 skips 4xx swaps; 422 carries the validation message. First match wins, so 422 must precede [45]...
htmx.config.responseHandling = [{code:"204",swap:false},{code:"422",swap:true,error:false},{code:"[23]..",swap:true},{code:"[45]..",swap:false,error:true},{code:"...",swap:false}];

// Header name must match AddAntiforgery HeaderName in Program.cs.
document.body.addEventListener('htmx:configRequest', function (event) {
    var meta = document.querySelector('meta[name="csrf-token"]');
    if (!meta) return;
    if (new URL(event.detail.path, location.href).origin !== location.origin) return;
    event.detail.headers['RequestVerificationToken'] = meta.content;
});

// An expired session makes the browser follow the login redirect inside the XHR; swapping that page into a card would be wrong.
document.body.addEventListener('htmx:beforeSwap', function (event) {
    var finalUrl = event.detail.xhr && event.detail.xhr.responseURL;
    if (finalUrl && new URL(finalUrl, location.href).pathname === '/Login') {
        event.detail.shouldSwap = false;
        window.location.href = finalUrl;
    }
});

document.body.addEventListener('htmx:responseError', function (event) {
    if (event.detail.target) {
        event.detail.target.textContent = 'The request failed. Reload the page and try again.';
    }
});

let sseOpenCount = 0;
let sseFailed = false;
let hiddenSince = null;
const HIDDEN_RESYNC_MS = 30000;
const SSE_RELOAD_KEY = 'sse-reload';

function resyncLive() {
    htmx.trigger(document.body, 'board:resync');
}

document.body.addEventListener('htmx:sseOpen', function () {
    try {
        sessionStorage.removeItem(SSE_RELOAD_KEY);
    } catch (e) {
        // Blocked storage makes the later getItem throw, so the page never reloads (no reload loop).
    }
    if (sseOpenCount > 0 || sseFailed) {
        resyncLive();
    }
    sseOpenCount++;
});

document.body.addEventListener('htmx:sseError', function (event) {
    sseFailed = true;
    var source = event.detail && event.detail.source;
    if (!source || source.readyState !== EventSource.CLOSED) return;
    var opensAtError = sseOpenCount;
    fetch(location.href, { cache: 'no-store' })
        .then(function (response) {
            // A stream that reopened while the fetch was in flight means the page is healthy.
            if (!response.ok || sseOpenCount !== opensAtError) return;
            if (sessionStorage.getItem(SSE_RELOAD_KEY)) return;
            sessionStorage.setItem(SSE_RELOAD_KEY, '1');
            location.reload();
        })
        .catch(function () {
            // A failed fetch or blocked storage means no reload; sse.js keeps retrying.
        });
});

document.addEventListener('visibilitychange', function () {
    if (document.visibilityState === 'hidden') {
        hiddenSince = Date.now();
        return;
    }
    if (hiddenSince !== null && Date.now() - hiddenSince >= HIDDEN_RESYNC_MS) {
        resyncLive();
    }
    hiddenSince = null;
});
