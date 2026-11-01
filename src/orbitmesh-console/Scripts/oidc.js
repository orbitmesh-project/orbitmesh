// The Console signs people in with the standard browser-application flow: Authorization Code + PKCE against the Server's own
// authorization endpoint (oidc-client-ts, vendored under Libs/). The Server shows the sign-in page - the Console never sees
// a password - and answers with a short access token (minutes) and a rotating refresh token.
//
// Nothing is written to the browser's storage except the one-time PKCE state that has to survive the redirect (sessionStorage):
// the tokens live in this page's memory only. A page reload therefore signs in again, which is a redirect to the Server that
// comes straight back while its own sign-in is still valid - the identity provider (Authelia...) is not involved unless that
// sign-in has ended.

const lib = window.oidc;
if (!lib || typeof lib.UserManager !== "function") {
    throw new Error("oidc: Libs/oidc-client-ts/oidc-client-ts.min.js must be loaded before this script.");
}

export const CLIENT_ID = "orbitmesh-console";

let manager = null;
let user = null;
let base = "";
let callbackPath = "";
const renewedListeners = new Set();
const failureListeners = new Set();

// serverUri: where the Server is (the authorization endpoint lives there). routerBase: the path this Console is served under
// ("/console-next"), whose "/signin-callback" is where the Server sends the browser back.
export function configure(serverUri, routerBase) {
    const authority = serverUri.replace(/\/+$/, "");
    base = routerBase.replace(/\/+$/, "");
    // One level under the base, not "/auth/callback": index.html names its scripts and styles relatively, so a deeper path would
    // look for them in the wrong folder.
    callbackPath = base + "/signin-callback";
    manager = new lib.UserManager({
        authority,
        // Spelled out: no discovery request, and nothing to allow in CORS beyond the token endpoint.
        metadata: {
            issuer: authority + "/",
            authorization_endpoint: authority + "/connect/authorize",
            token_endpoint: authority + "/connect/token"
        },
        client_id: CLIENT_ID,
        redirect_uri: window.location.origin + callbackPath,
        response_type: "code",
        // No "openid": this is plain OAuth - the Server's /rest/auth/me says who the token belongs to.
        scope: "offline_access",
        loadUserInfo: false,
        userStore: new lib.WebStorageStateStore({ store: new lib.InMemoryWebStorage() }),
        stateStore: new lib.WebStorageStateStore({ store: window.sessionStorage }),
        // Renewed with the refresh token a minute before the access token ends (one at a time: a refresh token used twice
        // ends the whole chain, so renewals are never started from anywhere else).
        automaticSilentRenew: true,
        accessTokenExpiringNotificationTimeInSeconds: 60
    });
    manager.events.addUserLoaded((renewed) => {
        user = renewed;
        renewedListeners.forEach((listener) => listener(renewed.access_token));
    });
    manager.events.addSilentRenewError((error) => failureListeners.forEach((listener) => listener(error)));
}

// Called once at start-up, before the router. On the way back from the Server (the callback address) it trades the code for
// tokens and puts the address bar back where the person was going; otherwise there is simply no session yet.
export async function startup() {
    if (window.location.pathname === callbackPath) {
        try {
            user = await manager.signinRedirectCallback();
        } catch (error) {
            window.history.replaceState(null, "", base + "/login");
            return { signedIn: false, error, returnTo: "/login" };
        }
        // Only a path of this Console: a state is not trusted to carry the browser anywhere else. It is given back relative to the
        // base (the router's own addresses), for app.js to navigate to - the router read the address bar before this ran.
        const wanted = user.state && typeof user.state.returnTo === "string" ? user.state.returnTo : "";
        const returnTo = wanted.startsWith(base + "/") && !wanted.startsWith(base + "//") ? wanted.slice(base.length) : "/";
        window.history.replaceState(null, "", base + returnTo);
        return { signedIn: true, error: null, returnTo };
    }
    // Leftovers of a sign-in that was started and never came back (a closed tab...).
    await manager.clearStaleState().catch(() => {});
    user = await manager.getUser();
    return { signedIn: user != null, error: null, returnTo: null };
}

// Sends the browser to the Server's sign-in page; it comes back to the callback address and from there to returnTo.
export function signIn(returnTo) {
    return manager.signinRedirect({ state: { returnTo } });
}

export const accessToken = () => (user && !user.expired ? user.access_token : null);

export function onTokenRenewed(listener) {
    renewedListeners.add(listener);
    return () => renewedListeners.delete(listener);
}

// The refresh token was refused (the session ended, the account was disabled...): signing in again is the only way on.
export function onRenewalFailed(listener) {
    failureListeners.add(listener);
    return () => failureListeners.delete(listener);
}

export async function signOut() {
    manager.stopSilentRenew();
    user = null;
    try {
        await manager.removeUser();
    } catch {
        // Nothing stored beyond this page's memory.
    }
}
