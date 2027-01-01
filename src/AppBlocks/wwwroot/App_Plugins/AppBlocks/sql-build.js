import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, nothing } from "@umbraco-cms/backoffice/external/lit";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import { UMB_DOCUMENT_WORKSPACE_CONTEXT } from "@umbraco-cms/backoffice/document";
import { umbExtensionsRegistry } from "@umbraco-cms/backoffice/extension-registry";
import { umbOpenModal } from "@umbraco-cms/backoffice/modal";
import { isAdministrator } from "./api.js";

const builder = "AppBlocks.Sql.Modal";

/**
 * Opens the SQL plugin's builder on the query of a field, and tells what comes back in a `built` event. It shows nothing without that
 * plugin, or to someone the plugin's endpoints refuse.
 */
export default class SqlBuild extends UmbLitElement {
    /** @prop connection the query's connection. Without one it is what the document's own Connection property says.
     *  @prop source whether the field takes a row source, which has rules of its own and can be a table's name. */
    static properties = { value: {}, connection: {}, source: { type: Boolean }, disabled: { type: Boolean }, allowed: { state: true } };
    constructor() {
        super();
        if (!umbExtensionsRegistry.isRegistered(builder)) return;
        this.consumeContext(UMB_AUTH_CONTEXT, async auth => { if (auth) this.allowed = await isAdministrator(); });
        this.consumeContext(UMB_DOCUMENT_WORKSPACE_CONTEXT, workspace => { this.workspace = workspace; });
    }
    async build() {
        const connection = this.connection || this.workspace?.getData()?.values?.find(value => value.alias === "connection")?.value || "AppBlocksDb";
        const built = await umbOpenModal(this, builder, { data: { sql: this.value ?? "", connection, source: !!this.source }, modal: { type: "sidebar", size: "full" } }).catch(() => undefined);
        if (built && built.sql !== (this.value ?? "")) this.dispatchEvent(new CustomEvent("built", { detail: { sql: built.sql } }));
    }
    render() {
        return this.allowed ? html`<uui-button look="secondary" label="Build" ?disabled=${this.disabled} @click=${this.build}>Build</uui-button>` : nothing;
    }
}
customElements.define("appblocks-sql-build", SqlBuild);
