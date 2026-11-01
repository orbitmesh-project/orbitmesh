import { router } from "./router.js";
import { store } from "./store.js";
import * as managementApi from "./management-api.js";
import { fetchSession } from "./auth.js";
import * as oidc from "./oidc.js";
import Toast from "./Toast.js";
import ConfirmDialog from "./ConfirmDialog.js";

const { createApp } = Vue;

const App = {
    components: { Toast, ConfirmDialog },
    data() {
        // index.html already set this synchronously (before Vue even loads) to avoid a flash of the
        // wrong theme - just read it back here so the toggle button reflects the real state.
        return { store, showUpdates: false, applying: {}, theme: document.documentElement.dataset.theme };
    },
    computed: {
        updateCount() {
            return Object.keys(this.store.componentUpdates).length;
        },
        fleetGroupActive() {
            return ["/edges", "/packages", "/variables"].includes(this.$route.path);
        },
        administrationGroupActive() {
            return ["/repository", "/credentials", "/sso", "/configuration", "/scheduledtasks"].includes(this.$route.path);
        }
    },
    methods: {
        toggleTheme() {
            this.theme = this.theme === "light" ? "dark" : "light";
            document.documentElement.dataset.theme = this.theme;
            localStorage.setItem("theme_v2", this.theme);
        },
        async applyUpdate(name, update) {
            this.applying[name] = true;
            try {
                if (update.kind === "server") {
                    await managementApi.applyUpdate();
                } else {
                    await managementApi.applyStaticSiteUpdate(update.slug);
                }
                await this.store.requestLatestVersions();
            } finally {
                this.applying[name] = false;
            }
        }
    },
    template: `
        <div id="shell">
            <header>
                <strong>OrbitMesh</strong>
                <span class="badge" :class="store.connectionState.toLowerCase()">{{ store.connectionState }}</span>
                <nav v-if="store.isLoggedIn">
                    <router-link to="/">Home</router-link>
                    <router-link to="/telemetry">Telemetry</router-link>
                    <router-link to="/messages">Messages</router-link>
                    <router-link to="/console">Console log<span v-if="store.unreadErrorCount > 0" class="nav-badge">{{ store.unreadErrorCount }}</span></router-link>
                    <div class="nav-group" :class="{ 'router-link-active': fleetGroupActive }">
                        <span class="nav-group-label">Fleet</span>
                        <div class="nav-dropdown">
                            <router-link to="/edges">Edges</router-link>
                            <router-link to="/packages">Packages</router-link>
                            <router-link to="/variables">Variables</router-link>
                        </div>
                    </div>
                    <div class="nav-group" :class="{ 'router-link-active': administrationGroupActive }">
                        <span class="nav-group-label">Administration</span>
                        <div class="nav-dropdown">
                            <router-link to="/repository">Repository</router-link>
                            <router-link to="/credentials">Credentials</router-link>
                            <router-link to="/sso">Single sign-on</router-link>
                            <router-link to="/configuration">Configuration</router-link>
                            <router-link to="/scheduledtasks">Scheduled Tasks</router-link>
                        </div>
                    </div>
                </nav>
                <div class="header-actions">
                    <div v-if="store.isLoggedIn && store.managementAvailable" class="update-bell">
                        <button class="header-btn" @click="showUpdates = !showUpdates" :class="{ badge: updateCount > 0 }" title="Component updates">
                            &#128276;<span v-if="updateCount > 0">&nbsp;{{ updateCount }}</span>
                        </button>
                        <div v-if="showUpdates" class="update-panel">
                            <div v-if="updateCount === 0" class="empty">Everything is up to date.</div>
                            <div v-for="(update, name) in store.componentUpdates" :key="name" class="update-row">
                                <span>{{ name }} &rarr; {{ update.version }}</span>
                                <button :disabled="applying[name]" @click="applyUpdate(name, update)">{{ applying[name] ? 'Applying...' : 'Apply' }}</button>
                            </div>
                            <button @click="store.forceCheckForUpdates()">Check now</button>
                        </div>
                    </div>
                    <button class="header-btn theme-toggle" @click="toggleTheme" :title="theme === 'light' ? 'Switch to dark theme' : 'Switch to light theme'">
                        {{ theme === 'light' ? '\u{1F319}' : '\u{2600}\u{FE0F}' }}
                    </button>
                    <button v-if="store.isLoggedIn" class="header-btn logout-button" @click="store.logout(); $router.push('/login')">Logout</button>
                </div>
            </header>
            <main>
                <router-view></router-view>
            </main>
            <footer v-if="store.isLoggedIn" class="app-footer">
                <span>Connected to {{ store.orbitmeshServerUri }} as {{ store.username }}<span v-if="store.versions.installedServer"> - server v{{ store.versions.installedServer }}</span></span>
                <span v-if="store.versions.installedConsole">Console v{{ store.versions.installedConsole }}</span>
                <span>&copy; {{ new Date().getFullYear() }} OrbitMesh</span>
            </footer>
            <toast></toast>
            <confirm-dialog></confirm-dialog>
        </div>
    `
};

const app = createApp(App);

// Where the Server is: this page's own origin, unless a config.json next to index.html says the Console is hosted apart from it
// ({ "serverUri": "https://orbitmesh.example.com" }; that origin must list this one in its AllowedOrigins).
async function loadServerUri() {
    try {
        const response = await fetch(router.options.history.base + "/config.json", { cache: "no-store" });
        if (response.ok && (response.headers.get("content-type") || "").includes("json")) {
            const config = await response.json();
            if (typeof config.serverUri === "string" && /^https?:\/\//i.test(config.serverUri)) {
                return config.serverUri.replace(/\/+$/, "");
            }
        }
    } catch {
        // No config.json (the usual case) or an unreadable one: the Server is where this page came from.
    }
    return window.location.origin;
}

// Signing in is a trip to the Server's own sign-in page and back (see oidc.js). On the way back the code is traded for a token
// here, before the router makes its first navigation (whose guard reads store.isLoggedIn); a page reload makes the same trip, which
// the Server answers at once while its own sign-in is still valid. Then the SignalR connections are opened to match.
store.orbitmeshServerUri = await loadServerUri();
oidc.configure(store.orbitmeshServerUri, router.options.history.base);
const started = await oidc.startup();
if (started.error) {
    store.loginError = "Sign-in didn't complete" + (started.error.message ? ": " + started.error.message : ".");
}
await store.restoreSession();
// Back from the Server's sign-in page: go where the person was heading (the router itself still thinks it is at the callback address).
if (started.returnTo) {
    await router.replace(started.returnTo);
}

app.use(router);
app.mount("#app");

// store.isLoggedIn otherwise only ever changes on an explicit signIn()/logout() call - it does not
// react on its own to the session actually expiring, or to the server rejecting it (access
// revoked, password changed elsewhere). Without this, a user sitting on a page with no navigation
// event to trigger the router guard would be left staring at a "logged in" shell that can't load or
// save anything, instead of being bounced to /login.
function forceLogout(message) {
    if (!store.isLoggedIn) {
        return;
    }
    store.logout();
    router.push("/login");
    store.notify(message, "error");
}

// A management call refused with 401/403 doesn't mean the session is gone: the Server also answers 403 to a
// signed-in person who is simply not allowed to do that (a scope they lack, a change that would hand out
// scopes they don't hold). Ask the Server whether the session still exists, and only then sign out - the
// refusal itself reaches the page that made the call, which shows it.
managementApi.setUnauthorizedHandler(() => checkSessionStillValid());

// The refresh token was refused (the session ended on the Server, the account was disabled...): nothing renews the token any more.
oidc.onRenewalFailed(() => forceLogout("Your session has ended. Please sign in again."));

// Every minute (and when the tab comes back to the foreground) ask the server whether the session is
// still good. This both notices a session that was revoked, expired or lost in a server restart, and counts
// as activity - it's what keeps an open Console from idling out. null means "no session"; undefined means
// the server couldn't be reached, which the SignalR reconnect logic already shows and is not a sign-out.
async function checkSessionStillValid() {
    if (!store.isLoggedIn) {
        return;
    }
    const session = await fetchSession(store.orbitmeshServerUri);
    if (session === null) {
        forceLogout("Your session has expired. Please log in again.");
    }
}

setInterval(checkSessionStillValid, 60000);
document.addEventListener("visibilitychange", () => {
    if (!document.hidden) {
        checkSessionStillValid();
    }
});
