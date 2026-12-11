import { AppEditor, pathBase } from "./editor-base.js";
import { html } from "@umbraco-cms/backoffice/external/lit";
import { UMB_PROPERTY_DATASET_CONTEXT } from "@umbraco-cms/backoffice/property";
import { UMB_DOCUMENT_WORKSPACE_CONTEXT } from "@umbraco-cms/backoffice/document";
import { UMB_BLOCK_MANAGER_CONTEXT } from "@umbraco-cms/backoffice/block";
import { appBlocksRequest } from "../AppBlocks/api.js";
import { enclosingWorkspace } from "./workspace-context.js";
import { json, values } from "./preview-model.js";

// Every block of a page's values, nested ones included, as parent-form-picker.js reads them.
function blocksIn(properties) {
    const blocks = [];
    for (const property of properties ?? []) {
        const value = json(property.value);
        for (const content of value?.contentData ?? []) blocks.push(content, ...blocksIn(content.values));
    }
    return blocks;
}
const text = value => value == null || value === "" ? "" : typeof value === "string" ? value : JSON.stringify(value);

export default class ReportStateEditor extends AppEditor {
    static properties = { ...AppEditor.properties, dataSource: {state:true}, loading: {state:true} };
    constructor() {
        super();
        this.consumeContext(UMB_PROPERTY_DATASET_CONTEXT, async context => {
            this.observe(await context?.propertyValueByAlias("pageSize"), value => { this.pageSize = value; }, "report-page-size");
            this.observe(await context?.propertyValueByAlias("dataSource"), value => {
                if (this.dataSource !== value) this.shadowRoot?.querySelector(".preview")?.replaceChildren();
                this.dataSource = value;
            }, "report-data-source");
            this.observe(await context?.propertyValueByAlias("parameters"), value => { this.parameters = value; }, "report-parameters");
            this.observe(await context?.propertyValueByAlias("parameterSource"), value => { this.parameterSource = value; }, "report-parameter-source");
        });
        this.consumeContext(UMB_BLOCK_MANAGER_CONTEXT, manager => this.observe(manager?.contents, items => { this.local = items; }, "report-blocks"));
    }
    async connectedCallback() {
        super.connectedCallback();
        const workspace = await enclosingWorkspace(this, UMB_DOCUMENT_WORKSPACE_CONTEXT);
        if (this.isConnected) this.observe(workspace?.data, data => { this.documentBlocks = blocksIn(data?.values); }, "report-document");
    }
    // The parameters the preview declares: the block's own, or those of the report it follows, as the page holds them now.
    get previewParameters() {
        if (!this.parameterSource) return text(this.parameters);
        const source = [...(this.local ?? []), ...(this.documentBlocks ?? [])].find(block => block.key === this.parameterSource);
        return text(values(source).parameters);
    }
    async preview() {
        this.loading = true;
        const selection = this.dataSource;
        try {
            const { name } = await appBlocksRequest("report-preview", { dataSource: selection, parameters: this.previewParameters });
            if (selection !== this.dataSource) return;
            await import(`${pathBase}/umbraco/reports/ui/ir.js`);
            const element = document.createElement("interactive-report");
            if (selection !== this.dataSource) return;
            element.setAttribute("report", name);
            element.setAttribute("api-base", `${pathBase}/umbraco/reports`);
            if (this.pageSize > 0) element.initialPageSize = this.pageSize;
            element.setAttribute("controls", "search columns rename columnSettings filter sort aggregate controlBreak highlight compute groupBy pivot chart pagination");
            element.editLink = null; element.createLink = null;
            if (this.value) element.initialDocument = JSON.parse(this.value);
            this.shadowRoot.querySelector(".preview").replaceChildren(element);
            this.error = "";
        } catch (error) { this.error = error.message; }
        finally { this.loading = false; }
    }
    capture() {
        try {
            const document = this.shadowRoot.querySelector("interactive-report").getReportDocument();
            // The schema is a transient response cache, not authored content. Parameter values and the cutoff belong to the reader:
            // defaults are set on the parameters, and a cutoff would freeze the report at this moment.
            for (const table of Object.values(document.tables ?? {})) delete table.schema;
            delete document.parameters; delete document.asOf;
            if (document.page) document.page.index = 1;
            this.change(JSON.stringify(document)); this.error = "";
        } catch { this.error = "Wait for the preview to load successfully before using its view."; }
    }
    render() {
        return html`<p>Choose columns, sorting, filters and presentation in the preview, then use that view. The configuration is saved with this block.</p>
            <p>${this.value ? "This block has a saved starting view." : "Showing all columns with the default view."}</p>
            <button type="button" ?disabled=${this.readonly || this.loading || !this.dataSource || !this.catalogue?.canPreview} @click=${this.preview}>${this.loading ? "Loading preview…" : "Configure view"}</button>
            <button type="button" ?disabled=${this.readonly || this.loading || !this.catalogue?.canPreview} @click=${this.capture}>Use this view</button>
            <button type="button" ?disabled=${this.readonly} @click=${() => this.change("")}>Reset view</button>
            ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : ""}<div class="preview"></div>`;
    }
}
customElements.define("app-report-state", ReportStateEditor);
