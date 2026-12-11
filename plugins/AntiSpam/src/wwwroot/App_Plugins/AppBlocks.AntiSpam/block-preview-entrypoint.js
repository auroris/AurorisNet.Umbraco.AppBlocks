import { BlockPreview, nestedBlockPreviews } from "../ApplicationBlocks/block-preview.js";
import { note } from "../ApplicationBlocks/preview-model.js";

function renderBlock(content) {
    return `<fieldset disabled><label><input type="checkbox"> Verification</label></fieldset>` + note(`${content.service || "Choose a verification service"} · ${content.size || "normal"} · Verification runs on the page only.`);
}

export function onInit() {
    nestedBlockPreviews.set("appAntiSpam", renderBlock);
}

export default class AntiSpamPreview extends BlockPreview {
    renderContent(alias, content) { return renderBlock(content); }
}
customElements.define("app-anti-spam-preview", AntiSpamPreview);
