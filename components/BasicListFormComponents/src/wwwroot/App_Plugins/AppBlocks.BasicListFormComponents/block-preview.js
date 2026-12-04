import { BlockPreview, nestedBlockPreviews } from "../ApplicationBlocks/block-preview.js";
import { button, escape, fieldFrame } from "../ApplicationBlocks/preview-model.js";

const enabled = value => [true, 1, "true", "1"].includes(value);

// The control each list field shows inside the frame every field's preview has.
const controls = {
    appSelect: content => `<select disabled><option>${escape(content.placeholder) || "Select a value"}</option></select>`,
    appSearchSelect: content => {
        const hint = enabled(content.allowFreeText) ? "Search or enter a value"
            : enabled(content.allowMultiple) ? "Search and select values" : "Search and select a value";
        return `<input disabled type="search" placeholder="${escape(content.placeholder) || hint}" value="${escape(content.defaultValue)}">`;
    },
    appShuttle: content => `<div class="preview-columns"><div><label>Available</label><select disabled size="3"><option>Choices from the configured list</option></select></div><div>${button("Add →")}${button("← Remove")}</div><div><label>Selected</label><select disabled size="3"><option>${escape(content.defaultValue)}</option></select></div></div>`,
};

const blocks = Object.fromEntries(Object.entries(controls).map(([alias, control]) => [alias, content => fieldFrame(content, control(content))]));

function register() {
    for (const [alias, render] of Object.entries(blocks)) nestedBlockPreviews.set(alias, render);
}
register();

export function onInit() {
    register();
}

export default class ListFieldPreview extends BlockPreview {
    renderContent(alias, content, settings) { return blocks[alias]?.(content) ?? super.renderContent(alias, content, settings); }
}
customElements.define("app-list-field-preview", ListFieldPreview);
