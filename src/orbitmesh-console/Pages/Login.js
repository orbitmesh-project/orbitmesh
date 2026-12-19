import { store } from "../Scripts/store.js";
import * as oidc from "../Scripts/oidc.js";
import { getSetupStatus, createAdminAccount } from "../Scripts/management-api.js";
import Brand from "../Scripts/Brand.js";

// Signing in happens on the Server's own page (see Scripts/oidc.js): it asks for the password, or sends the person to the
// identity provider (Authelia...), then brings the browser back here with a token. This page only does the two things that
// can't be done there: create the very first administrator, and start the trip.
export default {
    components: { Brand },
    props: {},
    data() {
        return { needsSetup: false, checking: true, username: "Administrator", password: "", confirmPassword: "", error: null, submitting: false, store };
    },
    async mounted() {
        this.error = store.loginError;
        store.loginError = null;
        // A fresh install (zero credentials and no identity provider) has nothing to sign in with, hence this first-run
        // check: create the sole admin account before anything else.
        try {
            const status = await getSetupStatus(store.orbitmeshServerUri);
            this.needsSetup = status.NeedsSetup;
        } catch {
            // Server unreachable, or setup already gated some other way - fall through to the sign-in trip, which
            // surfaces a real problem on the Server's own page.
        } finally {
            this.checking = false;
        }
        if (!this.needsSetup && store.autoSignIn && !this.error) {
            this.signIn();
        }
    },
    methods: {
        signIn() {
            store.autoSignIn = true;
            // Back to the page that was asked for (or the home page): the path of this Console, which the callback checks again.
            const base = this.$router.options.history.base;
            const next = this.$route.query.next;
            const returnTo = typeof next === "string" && next.startsWith("/") && !next.startsWith("//") && next !== "/login" ? base + next : base + "/";
            oidc.signIn(returnTo).catch((err) => {
                this.error = err.message || "Couldn't reach the sign-in page.";
            });
        },
        async createAdmin() {
            this.error = null;
            if (this.password !== this.confirmPassword) {
                this.error = "Passwords do not match.";
                return;
            }
            this.submitting = true;
            try {
                await createAdminAccount(store.orbitmeshServerUri, this.username, this.password);
                this.needsSetup = false;
                this.password = "";
                this.confirmPassword = "";
                // IOptionsMonitor only picks up the write above once its file-watcher reload fires, which doesn't happen
                // instantly - the sign-in below can otherwise race it and see the pre-creation (empty) credential list
                // (same class of race already worked around in Credentials.js's upsert()).
                await new Promise((resolve) => setTimeout(resolve, 500));
                this.signIn();
            } catch (err) {
                this.error = err.message || "Couldn't create the account.";
            } finally {
                this.submitting = false;
            }
        }
    },
    template: `
        <div class="login-box">
            <h2 class="login-brand"><brand></brand></h2>
            <p v-if="checking" class="muted">Loading...</p>
            <template v-else>
                <p v-if="error" class="error" role="alert">{{ error }}</p>
                <form v-if="needsSetup" @submit.prevent="createAdmin">
                    <p class="muted">No account exists yet - create the admin account.</p>
                    <label>Username <input v-model="username" autocomplete="username" /></label>
                    <label>Password <input v-model="password" type="password" autocomplete="new-password" /></label>
                    <label>Confirm password <input v-model="confirmPassword" type="password" autocomplete="new-password" /></label>
                    <button type="submit" :disabled="submitting">{{ submitting ? 'Creating...' : 'Create admin account' }}</button>
                </form>
                <template v-else>
                    <p v-if="!error && store.autoSignIn" class="muted">Taking you to the sign-in page...</p>
                    <button type="button" @click="signIn">Sign in</button>
                </template>
            </template>
        </div>
    `
};
