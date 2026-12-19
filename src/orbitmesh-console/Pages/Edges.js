import { store } from "../Scripts/store.js";
import * as api from "../Scripts/management-api.js";
import Modal from "../Scripts/Modal.js";
import ActionMenu from "../Scripts/ActionMenu.js";

export default {
    // Modal was used in the template below without ever being registered: the access-key dialog rendered inline, with no Close button.
    components: { Modal, ActionMenu },
    data() {
        return {
            store, expanded: null, editCredential: "", saving: false, removing: {}, restarting: {}, checkingUpdate: {},
            newEdge: { name: "", credential: "" }, creating: false, errors: { newName: null, newCredential: null }, pendingErrors: {},
            pendingEdges: [], pendingNames: {}, approving: {}, dismissing: {}, pendingPollHandle: null,
            revealDialog: null, revealAck: false
        };
    },
    mounted() {
        // A hard reload straight to this route can mount before managementAvailable turns true.
        store.onManagementAvailable(() => {
            store.loadEdges();
            store.loadCredentials();
            this.loadPendingEdges();
            // Pending attempts aren't pushed live - poll for new ones.
            this.pendingPollHandle = setInterval(() => this.loadPendingEdges(), 5000);
        });
    },
    beforeUnmount() {
        if (this.pendingPollHandle) {
            clearInterval(this.pendingPollHandle);
        }
    },
    computed: {
        edgeList() {
            return Object.values(store.edges).sort((a, b) => a.Description.EdgeName.localeCompare(b.Description.EdgeName));
        }
    },
    methods: {
        packageCount(edgeName) {
            return Object.values(store.packages).filter((p) => p.EdgeName === edgeName).length;
        },
        // GetEdges reads IOptionsMonitor's CurrentValue, which only catches up with a config
        // write once its file-watcher reload fires - an immediate reload can race and read stale
        // data (same class of bug fixed for credentials and package deploys).
        async afterConfigWrite() {
            await new Promise((resolve) => setTimeout(resolve, 500));
            await store.loadEdges();
        },
        async createEdge() {
            // Say what is wrong next to the field (a toast is gone before it can be acted on), and put focus on the first one.
            this.errors = {
                newName: this.newEdge.name.trim() ? null : "Enter a name for the edge.",
                newCredential: this.newEdge.credential ? null : "Choose the credential this edge will use."
            };
            if (this.errors.newName || this.errors.newCredential) {
                this.$refs[this.errors.newName ? "newName" : "newCredential"]?.focus();
                return;
            }
            this.creating = true;
            try {
                await api.upsertEdge(this.newEdge.name.trim(), this.newEdge.credential);
                await this.afterConfigWrite();
                this.newEdge = { name: "", credential: "" };
            } finally {
                this.creating = false;
            }
        },
        toggleManage(s) {
            const name = s.Description.EdgeName;
            if (this.expanded === name) {
                this.expanded = null;
                return;
            }
            this.expanded = name;
            this.editCredential = s.Credential || "";
        },
        async saveCredential(s) {
            this.saving = true;
            try {
                await api.upsertEdge(s.Description.EdgeName, this.editCredential);
                await this.afterConfigWrite();
                this.expanded = null;
            } finally {
                this.saving = false;
            }
        },
        async remove(s) {
            const name = s.Description.EdgeName;
            if (!(await store.confirm(`Remove edge '${name}'? Its packages will no longer be able to connect.`, { title: "Remove edge", confirmLabel: "Remove", danger: true }))) {
                return;
            }
            this.removing[name] = true;
            try {
                await api.removeEdge(name);
                await this.afterConfigWrite();
            } finally {
                this.removing[name] = false;
            }
        },
        async restart(s) {
            const name = s.Description.EdgeName;
            if (!(await store.confirm(`Restart edge '${name}'? It will reconnect after the process relaunches.`, { title: "Restart edge", confirmLabel: "Restart" }))) {
                return;
            }
            this.restarting[name] = true;
            try {
                await store.controller.server.restartEdge(name);
            } finally {
                this.restarting[name] = false;
            }
        },
        async checkForUpdate(s) {
            const name = s.Description.EdgeName;
            this.checkingUpdate[name] = true;
            try {
                await store.controller.server.checkForEdgeUpdate(name);
                store.notify(`Update check requested for '${name}'.`, "success");
            } finally {
                this.checkingUpdate[name] = false;
            }
        },
        async loadPendingEdges() {
            try {
                const pending = await api.getPendingEdges();
                this.pendingEdges = pending;
                // Pre-fill with the declared name, but don't clobber an in-progress edit.
                for (const p of pending) {
                    if (!(p.InstanceId in this.pendingNames)) {
                        this.pendingNames[p.InstanceId] = p.EdgeName;
                    }
                }
            } catch {
                // Next poll tick just tries again.
            }
        },
        async approvePending(p) {
            const name = (this.pendingNames[p.InstanceId] || "").trim();
            if (!name) {
                this.pendingErrors[p.InstanceId] = "Enter a name for this edge.";
                document.getElementById("pending-name-" + p.InstanceId)?.focus();
                return;
            }
            this.approving[p.InstanceId] = true;
            try {
                const result = await api.approvePendingEdge(p.InstanceId, name);
                await this.loadPendingEdges();
                await store.loadEdges();
                await store.loadCredentials();
                if (!result.accessKey) {
                    // An Edge that enrolled with a key pair is given no secret: the Server recorded its public key.
                    store.notify(`'${result.name}' approved. It proves who it is with its own key - there is no access key to copy.`, "success");
                } else {
                    this.revealAck = false;
                    this.revealDialog = { name: result.name, label: "Access Key", value: result.accessKey };
                }
            } finally {
                this.approving[p.InstanceId] = false;
            }
        },
        async dismissPending(p) {
            if (!(await store.confirm(`Dismiss '${p.EdgeName}'? It can reappear here if it keeps trying to connect.`, { title: "Dismiss edge", confirmLabel: "Dismiss", danger: true }))) {
                return;
            }
            this.dismissing[p.InstanceId] = true;
            try {
                await api.dismissPendingEdge(p.InstanceId);
                await this.loadPendingEdges();
            } finally {
                this.dismissing[p.InstanceId] = false;
            }
        },
        closeReveal() {
            if (!this.revealAck) {
                return;
            }
            this.revealDialog = null;
        },
        async copyRevealed() {
            try {
                await navigator.clipboard.writeText(this.revealDialog.value);
                store.notify("Copied to clipboard.", "success");
            } catch {
                store.notify("Could not copy automatically - select and copy the value manually.", "error");
            }
        }
    },
    template: `
        <div>
            <h2>Edges</h2>
            <form class="deploy-form form-row" novalidate @submit.prevent="createEdge">
                <h3>Add edge</h3>
                <div class="field">
                    <label for="new-edge-name">Edge name <span aria-hidden="true">*</span></label>
                    <input id="new-edge-name" ref="newName" v-model="newEdge.name" placeholder="Edge name" autocomplete="off" aria-required="true"
                           :aria-invalid="errors.newName ? 'true' : null" :aria-describedby="errors.newName ? 'new-edge-name-error' : null"
                           @input="errors.newName = null" />
                    <p v-if="errors.newName" id="new-edge-name-error" class="field-error" role="alert">{{ errors.newName }}</p>
                </div>
                <div class="field">
                    <label for="new-edge-credential">Credential <span aria-hidden="true">*</span></label>
                    <select id="new-edge-credential" ref="newCredential" v-model="newEdge.credential" aria-required="true"
                            :aria-invalid="errors.newCredential ? 'true' : null" :aria-describedby="errors.newCredential ? 'new-edge-credential-error' : null"
                            @change="errors.newCredential = null">
                        <option value="" disabled>Credential...</option>
                        <option v-for="c in (store.credentials || [])" :key="c.Name" :value="c.Name">{{ c.Name }}</option>
                    </select>
                    <p v-if="errors.newCredential" id="new-edge-credential-error" class="field-error" role="alert">{{ errors.newCredential }}</p>
                </div>
                <button type="submit" class="btn-primary" :disabled="creating">{{ creating ? 'Adding...' : 'Add' }}</button>
            </form>
            <div v-if="store.managementAvailable && pendingEdges.length > 0" class="deploy-form">
                <h3>Pending edges</h3>
                <p class="hint">Waiting for approval - a matching credential and edge entry are created for you on approval. Everything in the first columns is self-declared by whoever enrolled, unauthenticated: only approve an edge you recognize (machine, platform and address).</p>
                <div class="table-scroll">
                <table class="data-table">
                    <thead>
                        <tr><th>Declared name</th><th style="width:150px">Machine</th><th style="width:90px">Platform</th><th style="width:140px">From</th><th style="width:150px">First seen</th><th style="width:150px">Last seen</th><th style="width:260px">Approve as</th><th style="width:160px">Actions</th></tr>
                    </thead>
                    <tbody>
                        <tr v-for="p in pendingEdges" :key="p.InstanceId">
                            <td>{{ p.EdgeName }} <span v-if="p.UsesKeyPair" class="badge allow" title="Enrolled with a public key: no access key will be issued">key pair</span></td>
                            <td>{{ p.MachineName }}</td>
                            <td>{{ p.Platform }}</td>
                            <td>{{ p.RemoteIp }}</td>
                            <td>{{ new Date(p.FirstSeenUtc).toLocaleString() }}</td>
                            <td>{{ new Date(p.LastSeenUtc).toLocaleString() }}</td>
                            <td>
                                <input class="w-full" :id="'pending-name-' + p.InstanceId" v-model="pendingNames[p.InstanceId]" placeholder="Name" aria-label="Approve as (edge name)"
                                       :aria-invalid="pendingErrors[p.InstanceId] ? 'true' : null" :aria-describedby="pendingErrors[p.InstanceId] ? 'pending-name-error-' + p.InstanceId : null"
                                       @input="pendingErrors[p.InstanceId] = null" />
                                <p v-if="pendingErrors[p.InstanceId]" :id="'pending-name-error-' + p.InstanceId" class="field-error" role="alert">{{ pendingErrors[p.InstanceId] }}</p>
                            </td>
                            <td class="actions">
                                <button type="button" class="btn-primary" :disabled="approving[p.InstanceId]" @click="approvePending(p)">{{ approving[p.InstanceId] ? 'Approving...' : 'Approve' }}</button>
                                <button class="btn-danger" :disabled="dismissing[p.InstanceId]" @click="dismissPending(p)">Dismiss</button>
                            </td>
                        </tr>
                    </tbody>
                </table>
                </div>
            </div>
            <div class="table-scroll">
            <table class="data-table">
                <thead>
                    <tr><th style="width:150px">Name</th><th style="width:130px">Status</th><th style="width:150px">Machine</th><th>OS</th><th style="width:90px">Runtime</th><th style="width:90px">Version</th><th style="width:130px">Credential</th><th style="width:90px">Packages</th><th style="width:170px">Actions</th></tr>
                </thead>
                <tbody>
                    <template v-for="s in edgeList" :key="s.Description.EdgeName">
                        <tr>
                            <td>{{ s.Description.EdgeName }}</td>
                            <td><span class="badge" :class="s.IsConnected ? 'connected' : 'disconnected'">{{ s.IsConnected ? 'Connected' : 'Disconnected' }}</span></td>
                            <td>{{ s.Description.MachineName }}</td>
                            <td>{{ s.Description.OSCaption }}</td>
                            <td>{{ s.Description.FxVersion }}</td>
                            <td>{{ s.Description.Version || '-' }}</td>
                            <td>{{ s.Credential || '-' }}</td>
                            <td>{{ packageCount(s.Description.EdgeName) }}</td>
                            <td class="actions" v-if="store.managementAvailable">
                                <button type="button" :aria-expanded="expanded === s.Description.EdgeName ? 'true' : 'false'" @click="toggleManage(s)">{{ expanded === s.Description.EdgeName ? 'Close' : 'Manage' }}</button>
                                <action-menu :label="'More actions for ' + s.Description.EdgeName">
                                    <button type="button" role="menuitem" :disabled="restarting[s.Description.EdgeName]" @click="restart(s)">{{ restarting[s.Description.EdgeName] ? 'Restarting...' : 'Restart' }}</button>
                                    <button type="button" role="menuitem" :disabled="checkingUpdate[s.Description.EdgeName]" @click="checkForUpdate(s)">{{ checkingUpdate[s.Description.EdgeName] ? 'Checking...' : 'Check for update' }}</button>
                                    <button type="button" role="menuitem" class="btn-danger" :disabled="removing[s.Description.EdgeName]" @click="remove(s)">Remove edge</button>
                                </action-menu>
                            </td>
                        </tr>
                        <tr v-if="expanded === s.Description.EdgeName">
                            <td colspan="9" class="detail-panel">
                                <div class="rule-row">
                                    <div class="rule-field">
                                        <label>Credential</label>
                                        <select v-model="editCredential">
                                            <option v-for="c in (store.credentials || [])" :key="c.Name" :value="c.Name">{{ c.Name }}</option>
                                        </select>
                                    </div>
                                    <button type="button" class="btn-primary" :disabled="saving" @click="saveCredential(s)">{{ saving ? 'Saving...' : 'Save' }}</button>
                                </div>
                            </td>
                        </tr>
                    </template>
                    <tr v-if="edgeList.length === 0"><td colspan="9" class="empty">No edge connected yet.</td></tr>
                </tbody>
            </table>
            </div>
            <modal :show="!!revealDialog" :title="revealDialog ? revealDialog.name + ' - ' + revealDialog.label : ''" @close="closeReveal">
                <template v-if="revealDialog">
                    <p>The edge picks this up automatically on its next status poll (within ~5s) and restarts. Copy it now, it won't be shown again - this is also the value to paste into this edge's <code>appsettings.json</code> (<code>Edge.OrbitMeshAccessKey</code>) if it needs to be applied by hand.</p>
                    <p><input class="w-full mono" :value="revealDialog.value" readonly @focus="$event.target.select()" /></p>
                    <button type="button" @click="copyRevealed">Copy</button>
                    <label class="d-block mt-12"><input type="checkbox" v-model="revealAck" /> I've saved this value</label>
                </template>
                <template #footer>
                    <button :disabled="!revealAck" @click="closeReveal">Close</button>
                </template>
            </modal>
        </div>
    `
};
