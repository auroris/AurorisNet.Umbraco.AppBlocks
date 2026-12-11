import { AppEditor } from "./editor-base.js";
import { UMB_DOCUMENT_WORKSPACE_CONTEXT } from "@umbraco-cms/backoffice/document";
import { UMB_BLOCK_MANAGER_CONTEXT, UMB_BLOCK_ELEMENT_PROPERTY_DATASET_CONTEXT } from "@umbraco-cms/backoffice/block";
import { enclosingWorkspace } from "./workspace-context.js";
import { json, values } from "./preview-model.js";

// The Interactive Report element type's shipped key (Schema/ContentTypes/appreport.xml).
const reportType = "9c1967ea-a547-54e4-524c-02ac6c281a06";

function reportsIn(properties) {
    const reports = [];
    for (const property of properties ?? []) {
        const block = json(property.value);
        for (const content of block?.contentData ?? []) {
            if (content.contentTypeKey === reportType) reports.push(content);
            reports.push(...reportsIn(content.values));
        }
    }
    return reports;
}

// Parameters from: the other Interactive Report blocks on this page, by Heading. It stores the chosen block's content key.
export default class ParameterSourcePicker extends AppEditor {
    static properties = { ...AppEditor.properties, local: { state: true }, documentReports: { state: true } };
    constructor() {
        super();
        this.consumeContext(UMB_BLOCK_MANAGER_CONTEXT, manager => this.observe(manager?.contents, items => this.local = items, "parameter-source-grid"));
        this.consumeContext(UMB_BLOCK_ELEMENT_PROPERTY_DATASET_CONTEXT, dataset => { this.datasetContext = dataset; });
    }
    async connectedCallback() {
        super.connectedCallback();
        const workspace = await enclosingWorkspace(this, UMB_DOCUMENT_WORKSPACE_CONTEXT);
        if (this.isConnected) this.observe(workspace?.data, data => this.documentReports = reportsIn(data?.values), "parameter-source-document");
    }
    render() {
        const options = new Map();
        for (const report of [...(this.documentReports ?? []), ...(this.local ?? []).filter(item => item.contentTypeKey === reportType)]) {
            if (report.key === this.datasetContext?.getUnique()) continue;
            options.set(report.key, { value: report.key, label: values(report).heading || "Report without a heading" });
        }
        return this.renderChoices([...options.values()], "Parameters from");
    }
}
customElements.define("app-parameter-source-picker", ParameterSourcePicker);
