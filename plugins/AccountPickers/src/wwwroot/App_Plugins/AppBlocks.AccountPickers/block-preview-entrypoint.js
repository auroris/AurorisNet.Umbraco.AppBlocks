import { BlockPreview, nestedBlockPreviews } from "../ApplicationBlocks/block-preview.js";
import { button, note } from "../ApplicationBlocks/preview-model.js";

function renderBlock(content) {
    return button(content.label || "Find account") + note(content.accountType || "Members");
}

export function onInit() {
    nestedBlockPreviews.set("56d572c9-2339-06cc-1ce8-4276cd9eeb7b", renderBlock);
}

export default class AccountPickersPreview extends BlockPreview {
    renderContent(alias, content) { return renderBlock(content); }
}
customElements.define("app-account-picker-preview", AccountPickersPreview);
