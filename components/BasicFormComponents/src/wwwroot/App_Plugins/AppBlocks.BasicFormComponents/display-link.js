import { registerFormPart } from "../ApplicationBlocks/form-coordination.js";
import { plain, recordAddress } from "../ApplicationBlocks/runtime-controls.js";

// A Display value shown as a link: its text is the field's value, and it leads somewhere only when there is a value
// and the address built from the record is one a page may link to.
registerFormPart("[data-display-link]", (link, form) => ({
    display(record) {
        const shown = plain([...form.querySelectorAll("[data-field]")].find(field => field.dataset.field === link.dataset.displayLink)?.value);
        const address = shown ? recordAddress(link.dataset.linkTemplate, { ...record.values, [link.dataset.displayLink]: shown }) : null;
        link.textContent = shown;
        if (address) link.setAttribute("href", address); else link.removeAttribute("href");
    },
    prepare: async () => null, reset() {}, dispose() {},
}));
