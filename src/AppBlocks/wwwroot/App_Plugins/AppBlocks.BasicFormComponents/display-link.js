import { registerFormPart } from "../ApplicationBlocks/form-coordination.js";
import { plain, recordAddress } from "../ApplicationBlocks/runtime-controls.js";
import { dateTimeText } from "../ApplicationBlocks/runtime-text.js";

// A Display value shown as a link: its text is the field's value, and it leads somewhere only when there is a value
// and the address built from the record is one a page may link to. A date-and-time value reads as date-time text, on the site's
// clock when one is set, as a Display value without a link does; the address keeps the stored value.
registerFormPart("[data-display-link]", (link, form) => ({
    display(record) {
        const field = [...form.querySelectorAll("[data-field]")].find(field => field.dataset.field === link.dataset.displayLink);
        const shown = plain(field?.value);
        const address = shown ? recordAddress(link.dataset.linkTemplate, { ...record.values, [link.dataset.displayLink]: shown }) : null;
        link.textContent = shown && field.dataset.kind === "datetime" ? dateTimeText(shown) : shown;
        if (address) link.setAttribute("href", address); else link.removeAttribute("href");
    },
    prepare: async () => null, reset() {}, dispose() {},
}));
