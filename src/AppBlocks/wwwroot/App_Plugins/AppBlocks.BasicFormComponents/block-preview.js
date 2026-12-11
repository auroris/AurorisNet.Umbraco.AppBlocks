import { BlockPreview, nestedBlockPreviews } from "../ApplicationBlocks/block-preview.js";
import { button, escape, fieldFrame, note } from "../ApplicationBlocks/preview-model.js";

// The control each basic field shows inside the frame every field's preview has.
function input(type, content) {
    return `<input disabled type="${type}" placeholder="${escape(content.placeholder)}" value="${escape(content.defaultValue)}" ${type === "checkbox" && [true, 1, "true", "1"].includes(content.defaultValue) ? "checked" : ""}>`;
}
const controls = {
    appText: content => input("text", content),
    appTextArea: content => `<textarea disabled rows="3" placeholder="${escape(content.placeholder)}">${escape(content.defaultValue)}</textarea>`,
    appNumber: content => input("number", content),
    // An editable date field has a Today button beside it unless the block leaves it out.
    appDate: content => content.hideTodayButton || content.readOnly ? input("date", content)
        : `<div class="app-field-control">${input("date", content)}${button("Today")}</div>`,
    appTime: content => input("time", content),
    appDateTime: content => input("datetime-local", content),
    appCheckbox: content => input("checkbox", content),
    appColor: content => input("color", content),
    appDisplay: content => `<output>${escape(content.defaultValue) || "Value from the record"}</output>`,
};

const blocks = {
    ...Object.fromEntries(Object.entries(controls).map(([alias, control]) => [alias, content => fieldFrame(content, control(content))])),
    appEmailLink: content => {
        const label = content.label || "Send email";
        const summary = [content.to && `To: ${content.to}`, content.subject && `Subject: ${content.subject}`].filter(Boolean).join(" · ");
        return `<div class="app-form-field"><label>${escape(label)}</label><div>${button(content.linkText || content.to || label)}</div><small>${escape(content.helpText)}</small></div>` + (summary ? note(summary) : note("Set a To address or template, such as {email}."));
    },
};

function register() {
    for (const [alias, render] of Object.entries(blocks)) nestedBlockPreviews.set(alias, render);
}
register();

export function onInit() {
    register();
}

export default class BasicFieldPreview extends BlockPreview {
    renderContent(alias, content, settings) { return blocks[alias]?.(content) ?? super.renderContent(alias, content, settings); }
}
customElements.define("app-basic-field-preview", BasicFieldPreview);
