import { BlockPreview, nestedBlockPreviews, previewFrames } from "../ApplicationBlocks/block-preview.js";
import { heading, note } from "../ApplicationBlocks/preview-model.js";

// The columns of each area: full width has one area across the grid, two columns two halves, three columns three thirds.
const columns = { appFullWidth: 12, appFormFullWidth: 12, appColumns: 6, appFormColumns: 6, appThreeColumns: 4, appFormThreeColumns: 4 };
function region(content, settings) {
    if (!content.heading?.trim()) return "";
    const collapsible = [true, 1, "1", "true"].includes(settings.collapsible);
    return heading(content.heading) + (collapsible ? note("Collapsible region") : "");
}

// A column layout shows only its areas; a region and a fieldset show their heading above theirs.
const blocks = {
    ...Object.fromEntries(Object.keys(columns).map(alias => [alias, () => ""])),
    appRegion: region,
    appFormRegion: region,
    appFieldset: content => heading(content.heading) + (content.helpText ? note(content.helpText) : ""),
};

function register() {
    for (const [alias, areaColumns] of Object.entries(columns)) previewFrames.set(alias, { areaColumns, split: areaColumns === 6 });
    // A form region folds in the editor, so a long form stays manageable.
    previewFrames.set("appFormRegion", { folds: true, name: "form region" });
    for (const [alias, render] of Object.entries(blocks)) nestedBlockPreviews.set(alias, render);
}
register();

export function onInit() {
    register();
}

export default class LayoutBlockPreview extends BlockPreview {
    renderContent(alias, content, settings) { return blocks[alias]?.(content, settings) ?? super.renderContent(alias, content, settings); }
}
customElements.define("app-layout-block-preview", LayoutBlockPreview);
