import { BlockPreview, nestedBlockPreviews } from "../ApplicationBlocks/block-preview.js";
import { button, note } from "../ApplicationBlocks/preview-model.js";

function renderBlock(content) {
    // The page draws Use my details after Find, in the picker's row, when the block offers it.
    const mine = [true, 1, "1", "true"].includes(content.useMyDetails) ? button("Use my details") : "";
    return button(content.label || "Find account") + mine + note(content.accountType || "Members");
}

export function onInit() {
    nestedBlockPreviews.set("appUmbracoAccountPicker", renderBlock);
}

export default class AccountPickersPreview extends BlockPreview {
    renderContent(alias, content) { return renderBlock(content); }
}
customElements.define("app-account-picker-preview", AccountPickersPreview);
