// Signing in is the Server's business (see oidc.js): the Server shows the sign-in page and answers with tokens, so there is
// nothing to type, store or compute here - this module only asks the Server who the token belongs to and ends the session.

import * as oidc from "./oidc.js";

function authUrl(serverUri, path) {
    return serverUri.replace(/\/+$/, "") + "/rest/auth/" + path;
}

function bearer() {
    const token = oidc.accessToken();
    return token ? { Authorization: "Bearer " + token } : null;
}

// Ends the session on the Server (which also ends the access token and its refresh token), then forgets the tokens.
export async function logout(serverUri) {
    const headers = bearer();
    if (headers) {
        try {
            await fetch(authUrl(serverUri, "logout"), { method: "POST", headers: { ...headers, EdgeName: "Console" } });
        } catch {
            // The session idles out on its own; nothing more to do from here.
        }
    }
    await oidc.signOut();
}

// The signed-in session ({ Name, Scopes, ExpiresUtc }), or null if there isn't a valid one. Calling it also
// counts as activity, which is what keeps an open Console from idling out.
export async function fetchSession(serverUri) {
    const headers = bearer();
    if (!headers) {
        return null;
    }
    try {
        const response = await fetch(authUrl(serverUri, "me"), { headers });
        return response.ok ? await response.json() : null;
    } catch {
        // Server unreachable: not the same as "signed out" - the SignalR reconnect logic deals with that.
        return undefined;
    }
}
