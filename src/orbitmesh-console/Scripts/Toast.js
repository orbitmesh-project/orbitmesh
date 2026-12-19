import { store } from "./store.js";
import Icon from "./Icon.js";

// Non-blocking replacement for the alert() dialogs the console used to pop for one-way messages -
// mounted once at the app root (see app.js) so any page can just call store.notify(...).
//
// The stack itself is a polite live region that exists before any toast does (a region added together
// with its content is not reliably announced), so a screen reader reads each new toast without moving
// focus; errors are role="alert" so they interrupt instead of waiting their turn.
export default {
    components: { Icon },
    data() {
        return { store };
    },
    template: `
        <div class="toast-stack" aria-live="polite" aria-relevant="additions">
            <transition-group name="toast">
                <div v-for="t in store.toasts" :key="t.id" class="toast" :class="'toast-' + t.type" :role="t.type === 'error' ? 'alert' : null">
                    <span>{{ t.message }}</span>
                    <button type="button" class="toast-close" aria-label="Dismiss notification" @click="store.dismissToast(t.id)"><icon name="x" :size="14"></icon></button>
                </div>
            </transition-group>
        </div>
    `
};
