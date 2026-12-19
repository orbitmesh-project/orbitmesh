import { router } from "./router.js";
import { store } from "./store.js";
import * as managementApi from "./management-api.js";
import { fetchSession } from "./auth.js";
import * as oidc from "./oidc.js";
import Toast from "./Toast.js";
import ConfirmDialog from "./ConfirmDialog.js";
import Icon from "./Icon.js";
import Brand from "./Brand.js";

const { createApp } = Vue;

const App = {
    components: { Toast, ConfirmDialog, Icon, Brand },
    data() {
        // index.html already set this synchronously (before Vue even loads) to avoid a flash of the
        // wrong theme - just read it back here so the toggle button reflects the real state.
        // openGroup: which header menu ("fleet" / "administration") is open, if any.
        return { store, showUpdates: false, openGroup: null, applying: {}, theme: document.documentElement.dataset.theme };
    },
    watch: {
        // Landing on a page (from a menu link, a keyboard Enter, the back button...) always closes the open menus.
        "$route.path"() {
            this.openGroup = null;
            this.showUpdates = false;
        }
    },
    mounted() {
        document.addEventListener("click", this.onDocumentClick);
        // Without a saved choice the theme follows the operating system, including when it flips (dark at night).
        this.systemTheme = window.matchMedia("(prefers-color-scheme: light)");
        this.systemTheme.addEventListener("change", this.onSystemThemeChange);
    },
    beforeUnmount() {
        document.removeEventListener("click", this.onDocumentClick);
        this.systemTheme?.removeEventListener("change", this.onSystemThemeChange);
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
        },
        updatesLabel() {
            return this.updateCount > 0 ? `Component updates, ${this.updateCount} available` : "Component updates";
        },
        themeLabel() {
            return this.theme === "light" ? "Switch to dark theme" : "Switch to light theme";
        }
    },
    methods: {
        // Header menus are disclosure buttons (click, Enter, Space; ArrowDown also opens and enters the list), not hover-only
        // popups: hover alone can't be reached from the keyboard or a touch screen. On a pointer that can hover, CSS still opens
        // them on hover as before.
        toggleGroup(name) {
            this.openGroup = this.openGroup === name ? null : name;
            this.showUpdates = false;
        },
        openGroupAndFocusFirst(name, event) {
            const group = event.currentTarget.closest(".nav-group");
            this.openGroup = name;
            this.showUpdates = false;
            this.$nextTick(() => group.querySelector(".nav-dropdown a")?.focus());
        },
        moveFocusInGroup(event, step) {
            const links = [...event.currentTarget.querySelectorAll("a")];
            if (links.length === 0) {
                return;
            }
            const index = links.indexOf(document.activeElement);
            links[(index + step + links.length) % links.length].focus();
        },
        // Escape closes the open menu and puts focus back on the button that opened it.
        closeGroup(name, event) {
            if (this.openGroup !== name) {
                return;
            }
            this.openGroup = null;
            event.currentTarget.querySelector(".nav-group-label")?.focus();
        },
        // Tabbing out of the menu (or clicking away) closes it; moving between its own links does not.
        onGroupFocusOut(name, event) {
            if (this.openGroup === name && !event.currentTarget.contains(event.relatedTarget)) {
                this.openGroup = null;
            }
        },
        toggleUpdates() {
            this.showUpdates = !this.showUpdates;
            this.openGroup = null;
        },
        closeUpdates(event) {
            if (!this.showUpdates) {
                return;
            }
            this.showUpdates = false;
            event.currentTarget.querySelector(".header-btn")?.focus();
        },
        onDocumentClick(event) {
            if (this.openGroup && !event.target.closest(".nav-group")) {
                this.openGroup = null;
            }
            if (this.showUpdates && !event.target.closest(".update-bell")) {
                this.showUpdates = false;
            }
        },
        // Skip link: past the header to the page itself. A plain "#main" href would make the router see a navigation.
        focusMain() {
            this.$refs.main?.focus();
        },
        onSystemThemeChange(event) {
            if (localStorage.getItem("theme_v2")) return; // the person chose one: keep it
            this.theme = event.matches ? "light" : "dark";
            document.documentElement.dataset.theme = this.theme;
        },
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
            <a class="skip-link" href="#main" @click.prevent="focusMain">Skip to main content</a>
            <header>
                <brand></brand>
                <span class="badge" role="status" :class="store.connectionState.toLowerCase()">{{ store.connectionState }}</span>
                <nav v-if="store.isLoggedIn" aria-label="Main">
                    <router-link to="/">Home</router-link>
                    <router-link to="/telemetry">Telemetry</router-link>
                    <router-link to="/messages">Messages</router-link>
                    <router-link to="/console">Console log<span v-if="store.unreadErrorCount > 0" class="nav-badge" aria-hidden="true">{{ store.unreadErrorCount }}</span><span v-if="store.unreadErrorCount > 0" class="visually-hidden">, {{ store.unreadErrorCount }} unread errors</span></router-link>
                    <div class="nav-group" :class="{ 'router-link-active': fleetGroupActive, open: openGroup === 'fleet' }"
                         @focusout="onGroupFocusOut('fleet', $event)" @keydown.esc="closeGroup('fleet', $event)">
                        <button type="button" class="nav-group-label" aria-controls="nav-menu-fleet" :aria-expanded="openGroup === 'fleet' ? 'true' : 'false'"
                                :aria-current="fleetGroupActive ? 'true' : null"
                                @click="toggleGroup('fleet')" @keydown.down.prevent="openGroupAndFocusFirst('fleet', $event)">Fleet</button>
                        <div class="nav-dropdown" id="nav-menu-fleet" @keydown.down.prevent="moveFocusInGroup($event, 1)" @keydown.up.prevent="moveFocusInGroup($event, -1)">
                            <router-link to="/edges">Edges</router-link>
                            <router-link to="/packages">Packages</router-link>
                            <router-link to="/variables">Variables</router-link>
                        </div>
                    </div>
                    <div class="nav-group" :class="{ 'router-link-active': administrationGroupActive, open: openGroup === 'administration' }"
                         @focusout="onGroupFocusOut('administration', $event)" @keydown.esc="closeGroup('administration', $event)">
                        <button type="button" class="nav-group-label" aria-controls="nav-menu-administration" :aria-expanded="openGroup === 'administration' ? 'true' : 'false'"
                                :aria-current="administrationGroupActive ? 'true' : null"
                                @click="toggleGroup('administration')" @keydown.down.prevent="openGroupAndFocusFirst('administration', $event)">Administration</button>
                        <div class="nav-dropdown" id="nav-menu-administration" @keydown.down.prevent="moveFocusInGroup($event, 1)" @keydown.up.prevent="moveFocusInGroup($event, -1)">
                            <router-link to="/repository">Repository</router-link>
                            <router-link to="/credentials">Credentials</router-link>
                            <router-link to="/sso">Single sign-on</router-link>
                            <router-link to="/configuration">Configuration</router-link>
                            <router-link to="/scheduledtasks">Scheduled Tasks</router-link>
                        </div>
                    </div>
                </nav>
                <div class="header-actions">
                    <div v-if="store.isLoggedIn && store.managementAvailable" class="update-bell" @keydown.esc="closeUpdates($event)">
                        <button type="button" class="header-btn" @click="toggleUpdates" :class="{ badge: updateCount > 0 }"
                                aria-controls="update-panel" :aria-expanded="showUpdates ? 'true' : 'false'" :aria-label="updatesLabel" :title="updatesLabel">
                            <icon name="bell"></icon><span v-if="updateCount > 0" aria-hidden="true">{{ updateCount }}</span>
                        </button>
                        <div v-if="showUpdates" id="update-panel" class="update-panel" role="region" aria-label="Component updates">
                            <div v-if="updateCount === 0" class="empty">Everything is up to date.</div>
                            <div v-for="(update, name) in store.componentUpdates" :key="name" class="update-row">
                                <span>{{ name }} &rarr; {{ update.version }}</span>
                                <button :disabled="applying[name]" @click="applyUpdate(name, update)">{{ applying[name] ? 'Applying...' : 'Apply' }}</button>
                            </div>
                            <button @click="store.forceCheckForUpdates()">Check now</button>
                        </div>
                    </div>
                    <button type="button" class="header-btn theme-toggle" @click="toggleTheme" :aria-label="themeLabel" :title="themeLabel">
                        <icon :name="theme === 'light' ? 'moon' : 'sun'"></icon>
                    </button>
                    <button v-if="store.isLoggedIn" type="button" class="header-btn logout-button" @click="store.logout(); $router.push('/login')">Logout</button>
                </div>
            </header>
            <main id="main" ref="main" tabindex="-1">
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
