import { BlockPreview, nestedBlockPreviews } from "../ApplicationBlocks/block-preview.js";
import { button, heading, note, table } from "../ApplicationBlocks/preview-model.js";

function render(content) {
    const title = heading(content.heading);
    const help = content.helpText ? note(content.helpText) : "";
    return title + help + table(String(content.fields || "").split(/[,\n]/).map(s => s.trim()).filter(Boolean), content.emptyMessage || "Rows from the configured data source") + (content.hideAdd ? "" : button(content.addLabel || "Add row")) + button(content.saveLabel || "Save");
}

export function onInit() {
    nestedBlockPreviews.set("appTabular", render);
}
onInit();

export default class TabularPreview extends BlockPreview {
    renderContent(alias, content, settings) {
        return alias === "appTabular" ? render(content) : super.renderContent(alias, content, settings);
    }
}
customElements.define("app-tabular-block-preview", TabularPreview);
