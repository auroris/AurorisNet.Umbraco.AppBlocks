import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, css } from "@umbraco-cms/backoffice/external/lit";
import { UmbChangeEvent } from "@umbraco-cms/backoffice/event";
import "./sql-build.js";

/** A query as plain text, with the builder where it is installed. */
export default class SqlText extends UmbLitElement {
    static properties = { value: {}, readonly: { type: Boolean } };
    static styles = css`textarea { box-sizing:border-box; display:block; width:100%; padding:10px; border:1px solid var(--uui-color-border); border-radius:4px; background:var(--uui-color-surface); color:inherit; font:13px monospace; resize:vertical; } appblocks-sql-build { display:block; margin-top:8px; }`;
    change(value) {
        if (this.readonly) return;
        this.value = value;
        this.dispatchEvent(new UmbChangeEvent());
    }
    render() {
        return html`<textarea aria-label="SQL" rows="6" spellcheck="false" .value=${this.value ?? ""} ?readonly=${this.readonly} @input=${event => this.change(event.target.value)}></textarea>
            <appblocks-sql-build .value=${this.value} ?disabled=${this.readonly} @built=${event => this.change(event.detail.sql)}></appblocks-sql-build>`;
    }
}
customElements.define("appblocks-sql-text", SqlText);
