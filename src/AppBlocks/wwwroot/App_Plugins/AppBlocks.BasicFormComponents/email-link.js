import { registerFormPart } from "../ApplicationBlocks/form-coordination.js";
import { buildMailto } from "../ApplicationBlocks/runtime-controls.js";

// An Email link block: a mailto: address built from the record the form shows and the values being edited, rebuilt as they change.
registerFormPart("[data-email-link]", (link, form) => {
    let record = null;
    function update() {
        if (!record) return;
        const current = { ...record.values };
        for (const field of form.querySelectorAll("[data-field]")) current[field.dataset.field] = field.type === "checkbox" ? field.checked : field.value;
        const { href, text } = buildMailto({
            to: link.dataset.to, cc: link.dataset.cc, bcc: link.dataset.bcc,
            subject: link.dataset.subject, body: link.dataset.body,
            linkText: link.dataset.linkText, emptyText: link.dataset.emptyText,
        }, current);
        link.textContent = text;
        if (href) link.setAttribute("href", href); else link.removeAttribute("href");
    }
    form.addEventListener("input", update);
    form.addEventListener("change", update);
    return {
        display(shown) { record = shown; update(); },
        prepare: async () => null, reset() {},
        dispose() { form.removeEventListener("input", update); form.removeEventListener("change", update); },
    };
});
