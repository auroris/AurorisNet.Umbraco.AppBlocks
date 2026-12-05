import { BlockPreview, nestedBlockPreviews } from "../ApplicationBlocks/block-preview.js";
import { button, note } from "../ApplicationBlocks/preview-model.js";

function renderBlock(content) {
    return button(content.label || "Find account") + note(content.accountType || "Members");
}

export function onInit() {
    nestedBlockPreviews.set("appUmbracoAccountPicker", renderBlock);
}

export default class AccountPickersPreview extends BlockPreview {
    renderContent(alias, content) { return renderBlock(content); }
}
customElements.define("app-account-picker-preview", AccountPickersPreview);
