import { BlockPreview } from "../ApplicationBlocks/block-preview.js";
import { button, heading, note, table, json } from "../ApplicationBlocks/preview-model.js";

import { startingColumns } from "./starting-columns.js";

export function renderReport(content) {
        const columns = startingColumns(json(content.initialState));
        return heading(content.heading) + `<div>${button("Search")}${button("Actions")}${content.createLabel ? button(content.createLabel) : ""}</div>`
            + table(columns, content.emptyMessage || "Report rows appear for the permitted visitor.")
            + note(`Data source: ${content.dataSource || "not selected"} · ${content.pageSize || 20} rows per page · Authoring preview`);
}
export default class ReportPreview extends BlockPreview {
    renderContent(alias, content) { return renderReport(content); }
}
customElements.define("app-report-preview", ReportPreview);
