import { BlockPreview, nestedBlockPreviews, previewStyles } from "../ApplicationBlocks/block-preview.js";
import { button, heading, note, table } from "../ApplicationBlocks/preview-model.js";

function renderBlock(content) {
    return heading(content.heading) + (content.helpText ? note(content.helpText) : "") + `<div class="preview-dropzone">${button("Choose files")}${note(content.allowedTypes || "Attachments")}</div>` + table(["File", "Purpose", "Size"], "Files appear for the selected record.");
}

export function onInit() {
    nestedBlockPreviews.set("0ebcb1a4-fee4-67c0-ffeb-000cf35c2be6", renderBlock);
    previewStyles.push(`.preview-dropzone{border:2px dashed #c8d3db;padding:14px;text-align:center}`);
}

export default class AttachmentsPreview extends BlockPreview {
    renderContent(alias, content) { return renderBlock(content); }
}
customElements.define("app-attachments-preview", AttachmentsPreview);
