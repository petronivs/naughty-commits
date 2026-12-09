const keyName = "naughty-commits.openrouter.key";
const pendingName = "naughty-commits.openrouter.pending";
const settingsName = "naughty-commits.settings";

export function getKey() {
    return sessionStorage.getItem(keyName);
}

export function setKey(value) {
    sessionStorage.removeItem(pendingName);
    if (value) sessionStorage.setItem(keyName, value);
    else sessionStorage.removeItem(keyName);
}

export function getSettings() {
    return sessionStorage.getItem(settingsName);
}

export function setSettings(value) {
    sessionStorage.setItem(settingsName, value);
}

function base64url(bytes) {
    return btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
}

export async function startSignIn(baseUri) {
    const callback = new URL(baseUri);
    if (callback.origin !== location.origin ||
        (callback.protocol !== "https:" && callback.hostname !== "localhost" && callback.hostname !== "127.0.0.1"))
        throw new Error("A secure, same-origin callback is required.");
    callback.search = "";
    callback.hash = "";
    const verifier = base64url(crypto.getRandomValues(new Uint8Array(32)));
    const state = base64url(crypto.getRandomValues(new Uint8Array(32)));
    const challenge = base64url(new Uint8Array(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(verifier))));
    const original = new URL(location.href);
    for (const name of ["code", "error", "error_description", "error_uri", "state"]) original.searchParams.delete(name);
    sessionStorage.setItem(pendingName, JSON.stringify({
        verifier, state, callback: callback.href, created: Date.now(), query: original.search
    }));
    const url = new URL("https://openrouter.ai/auth");
    url.searchParams.set("callback_url", callback.href);
    url.searchParams.set("code_challenge", challenge);
    url.searchParams.set("code_challenge_method", "S256");
    url.searchParams.set("state", state);
    location.assign(url.href);
}

export function consumeCallback(baseUri) {
    const current = new URL(location.href);
    const code = current.searchParams.get("code");
    const providerError = current.searchParams.has("error");
    if (!current.searchParams.has("code") && !providerError) return { code: null, verifier: null, error: null };
    const state = current.searchParams.get("state");
    let pending = null;
    try {
        // Strip provider credentials before touching fallible storage or exchanging the code.
        for (const name of ["code", "error", "error_description", "error_uri", "state"]) current.searchParams.delete(name);
        history.replaceState(history.state, "", current.pathname + current.search + current.hash);
        const raw = sessionStorage.getItem(pendingName);
        sessionStorage.removeItem(pendingName);
        if (raw) pending = JSON.parse(raw);
        const expected = new URL(baseUri);
        expected.search = "";
        expected.hash = "";
        if (!pending || pending.callback !== expected.href ||
            current.origin !== expected.origin || current.pathname !== expected.pathname ||
            typeof pending.verifier !== "string" || !/^[A-Za-z0-9_-]{43}$/.test(pending.verifier) ||
            !Number.isFinite(pending.created) || Date.now() - pending.created > 600000 ||
            Date.now() < pending.created)
            return { code: null, verifier: null, error: "This sign-in has expired or belongs to another page. Please reconnect." };
        if (pending.query) {
            const original = new URLSearchParams(pending.query);
            for (const [name, value] of original) if (!current.searchParams.has(name)) current.searchParams.append(name, value);
            history.replaceState(history.state, "", current.pathname + current.search + current.hash);
        }
        if (providerError) return { code: null, verifier: null, error: "OpenRouter sign-in was cancelled or declined. You can still use the local verdict." };
        if (!code || code.length > 4096 || state !== pending.state)
            return { code: null, verifier: null, error: "The sign-in callback could not be verified. Please reconnect." };
        return { code, verifier: pending.verifier, error: null };
    } catch {
        return { code: null, verifier: null, error: "Session storage is unavailable. Allow it and reconnect, or paste a key instead." };
    }
}
