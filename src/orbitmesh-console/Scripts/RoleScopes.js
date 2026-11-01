// A role (a named set of scopes the Server owns) plus the individual scopes added to it or taken away from it.
// Edits `cred` in place: Role, Scopes (held on top of the role) and DeniedScopes (taken away from it). With no
// role ("Custom"), Scopes is the whole list, exactly as before roles existed.

// The Edge/package connection scopes only mean something to a Machine credential: a person or a token can never use them.
const machineOnlyScopes = ["edge:connect", "package:connect"];

const roleBlurb = {
    Viewer: "Looks, changes nothing.",
    Operator: "Looks, and runs what is set up: control packages, send messages, purge telemetry.",
    Administrator: "Everything a person can do, including credentials and configuration.",
    Integration: "A script or dashboard: reads, and sends messages.",
    Edge: "What an Edge's own credential needs to open its connection."
};

const withScope = (list, scope, on) => (on ? (list.includes(scope) ? list : [...list, scope]) : list.filter((s) => s !== scope));

export default {
    props: {
        cred: { type: Object, required: true },
        // Credential kind the roles are picked for: "Human", "Token", "Machine".
        kind: { type: String, required: true },
        // From GET roles: [{ Name, Scopes, ForPeople }]
        roles: { type: Array, default: () => [] },
        // [{ category, scopes: [{ value, label, description }] }]
        catalog: { type: Array, required: true }
    },
    computed: {
        allowedRoles() {
            if (this.kind === "Human") {
                return this.roles.filter((r) => r.ForPeople);
            }
            if (this.kind === "Token") {
                return this.roles.filter((r) => r.ForPeople || r.Name === "Integration");
            }
            return this.roles;
        },
        roleScopes() {
            return this.roles.find((r) => r.Name === this.cred.Role)?.Scopes || [];
        },
        visibleCatalog() {
            if (this.kind === "Machine") {
                return this.catalog;
            }
            return this.catalog
                .map((g) => ({ ...g, scopes: g.scopes.filter((s) => !machineOnlyScopes.includes(s.value)) }))
                .filter((g) => g.scopes.length > 0);
        },
        effective() {
            const held = new Set([...this.roleScopes, ...(this.cred.Scopes || [])]);
            for (const denied of this.cred.DeniedScopes || []) {
                held.delete(denied);
            }
            return held;
        },
        summary() {
            const role = this.cred.Role;
            if (!role) {
                return "Pick exactly the scopes below.";
            }
            const extra = (this.cred.Scopes || []).filter((s) => !this.roleScopes.includes(s)).length;
            const denied = (this.cred.DeniedScopes || []).filter((s) => this.roleScopes.includes(s)).length;
            const tweaks = [extra > 0 ? `${extra} added` : "", denied > 0 ? `${denied} removed` : ""].filter(Boolean).join(", ");
            return `${roleBlurb[role] || ""}${tweaks ? ` (${tweaks})` : ""}`.trim();
        }
    },
    watch: {
        // A role that doesn't suit the new kind (the Edge role on a person) is dropped; a new person starts as a Viewer.
        kind: {
            immediate: true,
            handler() {
                this.cred.DeniedScopes ||= [];
                if (this.cred.Role && !this.allowedRoles.some((r) => r.Name === this.cred.Role) && this.roles.length > 0) {
                    this.cred.Role = null;
                    this.cred.Scopes = [];
                    this.cred.DeniedScopes = [];
                }
                if (!this.cred.Role && (this.cred.Scopes || []).length === 0 && this.kind === "Human" && this.allowedRoles.some((r) => r.Name === "Viewer")) {
                    this.setRole("Viewer");
                }
            }
        },
        roles() {
            // Roles arrive after the page opened: a new person can now start as a Viewer.
            if (!this.cred.Role && (this.cred.Scopes || []).length === 0 && this.kind === "Human" && this.allowedRoles.some((r) => r.Name === "Viewer")) {
                this.setRole("Viewer");
            }
        }
    },
    methods: {
        setRole(name) {
            if (!name) {
                // Custom: keep what the account holds right now, as an explicit list.
                this.cred.Scopes = [...this.effective];
                this.cred.DeniedScopes = [];
                this.cred.Role = null;
                return;
            }
            this.cred.Role = name;
            this.cred.Scopes = [];
            this.cred.DeniedScopes = [];
        },
        toggle(scope, on) {
            const denied = this.cred.DeniedScopes || [];
            if (!this.cred.Role) {
                this.cred.Scopes = withScope(this.cred.Scopes || [], scope, on);
            } else if (this.roleScopes.includes(scope)) {
                this.cred.DeniedScopes = withScope(denied, scope, !on);
            } else {
                this.cred.Scopes = withScope(this.cred.Scopes || [], scope, on);
            }
        },
        note(scope) {
            if (!this.cred.Role) {
                return "";
            }
            if (this.roleScopes.includes(scope)) {
                return (this.cred.DeniedScopes || []).includes(scope) ? "removed" : "";
            }
            return (this.cred.Scopes || []).includes(scope) ? "added" : "";
        }
    },
    template: `
        <div class="role-scopes">
            <div class="setting-row">
                <label>Role</label>
                <select :value="cred.Role || ''" @change="setRole($event.target.value)">
                    <option value="">Custom (pick scopes)</option>
                    <option v-for="r in allowedRoles" :key="r.Name" :value="r.Name">{{ r.Name }}</option>
                </select>
                <span class="muted">{{ summary }}</span>
            </div>
            <div class="scope-matrix">
                <div v-for="group in visibleCatalog" :key="group.category" class="scope-group">
                    <strong>{{ group.category }}</strong>
                    <label v-for="s in group.scopes" :key="s.value" :title="s.description">
                        <input type="checkbox" :checked="effective.has(s.value)" @change="toggle(s.value, $event.target.checked)" /> {{ s.label }}
                        <em v-if="note(s.value)" class="muted">{{ note(s.value) }}</em>
                    </label>
                </div>
            </div>
        </div>
    `
};
