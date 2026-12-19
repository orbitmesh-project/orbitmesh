import Icon from "./Icon.js";

// "More actions" menu for a table row: the one or two actions people use most stay visible as buttons, the
// rest (and the destructive ones) go in here instead of five equal buttons side by side. Put one
// <button role="menuitem"> per action in the slot.
//
// Keyboard (WAI-ARIA menu button): Enter, Space or Down opens it on the first item (Up on the last); Up/Down/Home/End
// move between items; Escape or Tab closes it and gives focus back to the button; a click elsewhere closes it too.
//
// The list is position:fixed, placed from the button's rectangle, because the tables sit in a .table-scroll
// (overflow:auto) that would clip an absolutely positioned popup; it closes on scroll or resize rather than drifting.
let nextMenuId = 1;

export default {
    components: { Icon },
    props: { label: { type: String, default: "More actions" } },
    data() {
        return { open: false, menuId: "action-menu-" + nextMenuId++, position: { top: 0, right: 0 } };
    },
    beforeUnmount() {
        this.stopListening();
    },
    methods: {
        items() {
            return [...this.$refs.panel.querySelectorAll('[role="menuitem"]:not(:disabled)')];
        },
        async show(focus) {
            const rect = this.$refs.trigger.getBoundingClientRect();
            this.position = { top: rect.bottom + 4, right: Math.max(8, window.innerWidth - rect.right) };
            this.open = true;
            await this.$nextTick();
            // Not enough room below the button: open upward instead of running off the bottom of the window.
            const panel = this.$refs.panel;
            if (panel && rect.bottom + 4 + panel.offsetHeight > window.innerHeight && rect.top - 4 - panel.offsetHeight > 0) {
                this.position = { top: rect.top - 4 - panel.offsetHeight, right: this.position.right };
            }
            const items = this.items();
            if (focus === "last") {
                items[items.length - 1]?.focus();
            } else if (focus) {
                items[0]?.focus();
            }
            window.addEventListener("scroll", this.close, true);
            window.addEventListener("resize", this.close);
            document.addEventListener("click", this.onDocumentClick, true);
        },
        stopListening() {
            window.removeEventListener("scroll", this.close, true);
            window.removeEventListener("resize", this.close);
            document.removeEventListener("click", this.onDocumentClick, true);
        },
        close(returnFocus) {
            if (!this.open) {
                return;
            }
            this.open = false;
            this.stopListening();
            if (returnFocus === true) {
                this.$refs.trigger?.focus();
            }
        },
        // event.detail is 0 for a click made with Enter or Space: a keyboard user lands on the first item right away.
        toggle(event) {
            if (this.open) {
                this.close(true);
            } else {
                this.show(event.detail === 0 ? "first" : false);
            }
        },
        onDocumentClick(event) {
            if (!this.$el.contains(event.target)) {
                this.close();
            }
        },
        onTriggerKeydown(event) {
            if (event.key === "ArrowDown" || event.key === "ArrowUp") {
                event.preventDefault();
                this.show(event.key === "ArrowUp" ? "last" : "first");
            }
        },
        onPanelKeydown(event) {
            const items = this.items();
            const index = items.indexOf(document.activeElement);
            const move = (target) => {
                event.preventDefault();
                items[(target + items.length) % items.length]?.focus();
            };
            if (event.key === "ArrowDown") {
                move(index + 1);
            } else if (event.key === "ArrowUp") {
                move(index - 1);
            } else if (event.key === "Home") {
                move(0);
            } else if (event.key === "End") {
                move(items.length - 1);
            } else if (event.key === "Escape") {
                event.stopPropagation();
                this.close(true);
            } else if (event.key === "Tab") {
                // Back on the button, not onward: the list is removed from the page right after this, and a Tab
                // left to run its course would step into an item that is about to vanish.
                event.preventDefault();
                this.close(true);
            }
        },
        // Choosing an item puts focus back on the menu's button *before* the item's own handler runs (this listener is on the
        // capture phase), then closes the list once the click is over. A dialog that the item opens thus remembers this
        // button - which stays in the page - as the thing to give focus back to, not an item that is about to vanish.
        onPanelClick(event) {
            if (event.target.closest('[role="menuitem"]')) {
                this.$refs.trigger?.focus();
                setTimeout(() => this.close(), 0);
            }
        }
    },
    template: `
        <span class="action-menu">
            <button type="button" ref="trigger" class="action-menu-trigger" aria-haspopup="menu" :aria-expanded="open ? 'true' : 'false'"
                    :aria-controls="menuId" :aria-label="label" :title="label"
                    @click="toggle" @keydown="onTriggerKeydown"><icon name="more" :size="16"></icon></button>
            <div v-if="open" ref="panel" :id="menuId" class="action-menu-panel" role="menu" :aria-label="label"
                 :style="{ top: position.top + 'px', right: position.right + 'px' }"
                 @keydown="onPanelKeydown" @click.capture="onPanelClick"><slot></slot></div>
        </span>
    `
};
