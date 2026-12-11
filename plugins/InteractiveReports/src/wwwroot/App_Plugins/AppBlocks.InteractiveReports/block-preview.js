import { BlockPreview } from "../ApplicationBlocks/block-preview.js";
import { button, heading, note, table, json, values } from "../ApplicationBlocks/preview-model.js";
import { UMB_BLOCK_MANAGER_CONTEXT } from "@umbraco-cms/backoffice/block";

import { startingColumns } from "./starting-columns.js";

// A report as the page draws it. A download-only block is a button labelled by its Heading; a report that follows another names it.
// headingOf answers the Heading of another block on the page by its key, or undefined when the preview cannot see it.
export function renderReport(content, headingOf = () => undefined) {
        const source = content.parameterSource ? note(`Follows ${headingOf(content.parameterSource) || "another report"}`) : "";
        if ([true, 1, "1", "true"].includes(content.downloadOnly))
                return `<div>${button(content.heading || "Download CSV")}</div>` + source
                        + note(`Data source: ${content.dataSource || "not selected"} · Download only · Authoring preview`);
        const columns = startingColumns(json(content.initialState));
        return heading(content.heading) + source + `<div>${button("Search")}${button("Actions")}${content.createLabel ? button(content.createLabel) : ""}</div>`
            + table(columns, content.emptyMessage || "Report rows appear for the permitted visitor.")
            + note(`Data source: ${content.dataSource || "not selected"} · ${content.pageSize || 20} rows per page · Authoring preview`);
}
export default class ReportPreview extends BlockPreview {
    static properties = { ...BlockPreview.properties, blocks: { state: true } };
    constructor() {
        super();
        this.consumeContext(UMB_BLOCK_MANAGER_CONTEXT, manager => this.observe(manager?.contents, items => { this.blocks = items; }, "report-preview-blocks"));
    }
    renderContent(alias, content) {
        return renderReport(content, key => values(this.blocks?.find(block => block.key === key)).heading);
    }
}
customElements.define("app-report-preview", ReportPreview);
