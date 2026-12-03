import { BlockPreview, nestedBlockPreviews, previewStyles } from "../ApplicationBlocks/block-preview.js";
import { escape, heading, note } from "../ApplicationBlocks/preview-model.js";

function renderBlock(content) {
    return heading(content.heading) + (content.helpText ? note(content.helpText) : "") + `<div class="preview-timeline"><div>Resources</div><div>Timeline · ${escape(content.daysBefore ?? 7)} days before / ${escape(content.daysAfter ?? 14)} days after</div><div>Scheduled resource</div><div><span class="preview-bar">Scheduled item</span></div></div>` + note(`Authoring example · rows: ${content.rowsSource || "not selected"} · bars: ${content.barsSource || "not selected"}`);
}

export function onInit() {
    nestedBlockPreviews.set("e3f870e7-e565-c78a-a924-8853afc0acac", renderBlock);
    previewStyles.push(`.preview-timeline{display:grid;grid-template-columns:1fr 3fr;gap:1px;background:#d5dfe6}
.preview-timeline>div{background:#f3f6f8;padding:10px}
.preview-bar{display:block;background:#c3dbe9;padding:6px;border-radius:4px;margin-left:15%;width:55%}`);
}

export default class SchedulesPreview extends BlockPreview {
    renderContent(alias, content) { return renderBlock(content); }
}
customElements.define("app-schedule-preview", SchedulesPreview);
