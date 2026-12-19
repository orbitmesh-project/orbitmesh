import Icon from "./Icon.js";

// Minimal reusable modal - console v2 otherwise favors inline expand panels (see Packages.js's
// "Manage" row), but a full value/detail view reads better as an overlay that doesn't reshuffle
// the table underneath it, and both Telemetry and Message Handlers need one.
//
// Keyboard behaviour (WAI-ARIA dialog pattern): focus moves inside when it opens (first control of
// the body, else of the footer - for a confirmation that is the safe "Cancel"), Tab and Shift+Tab
// stay inside, Escape closes, and focus returns to whatever opened it once it closes.
const FOCUSABLE = 'a[href], button, input:not([type="hidden"]), select, textarea, [tabindex]:not([tabindex="-1"])';
let nextModalId = 1;

export default {
    components: { Icon },
    props: { show: Boolean, title: { type: String, default: "" } },
    emits: ["close"],
    data() {
        return { titleId: "modal-title-" + nextModalId++ };
    },
    watch: {
        show(isOpen) {
            if (isOpen) {
                this.onOpen();
            } else {
                this.restoreFocus();
            }
        }
    },
    mounted() {
        if (this.show) {
            this.onOpen();
        }
    },
    beforeUnmount() {
        this.restoreFocus();
    },
    methods: {
        focusables() {
            const box = this.$refs.box;
            if (!box) {
                return [];
            }
            return [...box.querySelectorAll(FOCUSABLE)].filter((el) => !el.disabled && el.getClientRects().length > 0);
        },
        onOpen() {
            this.opener = document.activeElement instanceof HTMLElement ? document.activeElement : null;
            this.$nextTick(() => {
                const box = this.$refs.box;
                if (!box) {
                    return;
                }
                const target = this.focusables().find((el) => !el.classList.contains("modal-close")) || box;
                target.focus();
            });
        },
        restoreFocus() {
            const opener = this.opener;
            this.opener = null;
            // The opener can be gone by now (a table row re-rendered underneath): then leave focus where the browser put it.
            if (opener && document.contains(opener)) {
                opener.focus();
            }
        },
        onKeydown(event) {
            if (event.key === "Escape") {
                event.stopPropagation();
                this.$emit("close");
                return;
            }
            if (event.key !== "Tab") {
                return;
            }
            const items = this.focusables();
            if (items.length === 0) {
                event.preventDefault();
                this.$refs.box.focus();
                return;
            }
            const first = items[0];
            const last = items[items.length - 1];
            const active = document.activeElement;
            if (event.shiftKey && (active === first || active === this.$refs.box)) {
                event.preventDefault();
                last.focus();
            } else if (!event.shiftKey && active === last) {
                event.preventDefault();
                first.focus();
            }
        }
    },
    template: `
        <div v-if="show" class="modal-overlay" @click.self="$emit('close')" @keydown="onKeydown">
            <div class="modal-box" ref="box" role="dialog" aria-modal="true" :aria-labelledby="titleId" tabindex="-1">
                <div class="modal-header">
                    <h3 :id="titleId">{{ title }}</h3>
                    <button type="button" class="modal-close" aria-label="Close dialog" @click="$emit('close')"><icon name="x" :size="16"></icon></button>
                </div>
                <div class="modal-body"><slot></slot></div>
                <div class="modal-footer"><slot name="footer"></slot></div>
            </div>
        </div>
    `
};
