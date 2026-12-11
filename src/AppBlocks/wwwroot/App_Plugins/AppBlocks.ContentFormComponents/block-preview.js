import { BlockPreview, nestedBlockPreviews, previewFrames } from "../ApplicationBlocks/block-preview.js";
import { note, richText } from "../ApplicationBlocks/preview-model.js";

// The size of a CSS or JavaScript block, which its preview shows in place of the code.
function lines(source) {
    const count = source ? source.split(/\r\n|[\r\n]/).length - Number(/[\r\n]$/.test(source)) : 0;
    return `${count} ${count === 1 ? "line" : "lines"}`;
}

const blocks = {
    appRichText: content => `<div class="ah-rich-text">${richText(content.text) || note("Add rich text.")}</div>`,
    appHtml: content => content.html || note("Add HTML."),
    appCss: content => note(`CSS · ${lines(content.css || "")}`),
    appScript: content => note(`JavaScript · ${lines(content.script || "")}`),
};

function register() {
    previewFrames.set("appCss", { name: "CSS", code: content => lines(content?.css || "") });
    previewFrames.set("appScript", { name: "JavaScript", code: content => lines(content?.script || "") });
    for (const [alias, render] of Object.entries(blocks)) nestedBlockPreviews.set(alias, render);
}
register();

export function onInit() {
    register();
}

export default class ContentBlockPreview extends BlockPreview {
    renderContent(alias, content, settings) { return blocks[alias]?.(content) ?? super.renderContent(alias, content, settings); }
}
customElements.define("app-content-block-preview", ContentBlockPreview);
