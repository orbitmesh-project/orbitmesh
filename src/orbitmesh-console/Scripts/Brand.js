// The OrbitMesh logo. Two files because the artwork is one flat color: navy for a light page, white for a dark one.
// The theme picks which one shows (style.css: .brand-logo-*), so the swap needs no script and no flash.
// URLs are resolved from this module, not from the page: they keep working whatever route the console was opened on.
const onDark = new URL("../assets/logo-on-dark.svg", import.meta.url).href;
const onLight = new URL("../assets/logo-on-light.svg", import.meta.url).href;

export default {
    // The hidden copy is display:none, so a screen reader reads the name once.
    template: `
        <span class="brand">
            <img class="brand-logo brand-logo-dark" :src="onDark" alt="OrbitMesh" />
            <img class="brand-logo brand-logo-light" :src="onLight" alt="OrbitMesh" />
        </span>
    `,
    data() {
        return { onDark, onLight };
    }
};
