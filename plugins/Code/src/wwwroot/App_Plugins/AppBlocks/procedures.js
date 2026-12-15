import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, css } from "@umbraco-cms/backoffice/external/lit";
import "@umbraco-cms/backoffice/code-editor";
import { appBlocksRequest, backofficePath, pathBase } from "./api.js";

const blank = () => ({
    name: "", location: "CSharp", method: null, route: null,
    response: "Auto", maxRows: 1000, callers: null, memberGroups: [],
    allowAnonymousPost: false
});

const routeParameters = route => [...new Set([...(route ?? "").matchAll(/:([A-Za-z][A-Za-z0-9_]*)/g)].map(match => match[1]))];
const safeName = name => /^[A-Za-z][A-Za-z0-9_]*$/.test(name ?? "") ? name : "NewProcedure";
const keywords = new Set("abstract as base bool break byte case catch char checked class const continue decimal default delegate do double else enum event explicit extern false finally fixed float for foreach goto if implicit in int interface internal is lock long namespace new null object operator out override params private protected public readonly ref return sbyte sealed short sizeof stackalloc static string struct switch this throw true try typeof uint ulong unchecked unsafe ushort using virtual void volatile while".split(" "));

function csharpTemplate(name, route) {
    const safe = safeName(name);
    const parameters = routeParameters(route).map(p => `string ${keywords.has(p) ? "@" : ""}${p}`).join(", ");
    return `public sealed class ${safe}
{
    public object Execute(${parameters}) => "Hello"${routeParameters(route).map(p => ` + ${keywords.has(p) ? "@" : ""}${p}`).join("")};
}
`;
}

function sqlTemplate(provider, name, route, kind = "function", schema = "") {
    const safe = safeName(name);
    const parameters = routeParameters(route);
    const quotedSchema = !schema ? "" : provider === "sqlserver"
        ? `[${schema.replaceAll("]", "]]")}].`
        : `"${schema.replaceAll('"', '""')}".`;
    if (provider === "postgres") {
        const args = parameters.map(p => `"${p}" text`).join(", ");
        return kind === "function"
            ? `CREATE OR REPLACE FUNCTION ${quotedSchema}${safe.toLowerCase()}(${args}) RETURNS TABLE (message text)
LANGUAGE sql AS $$ SELECT 'Hello'::text $$;`
            : `CREATE OR REPLACE PROCEDURE ${quotedSchema}${safe.toLowerCase()}(${args})
LANGUAGE plpgsql AS $$ BEGIN NULL; END; $$;`;
    }
    if (provider?.startsWith("oracle"))
        return `CREATE OR REPLACE PROCEDURE ${quotedSchema}${safe.toUpperCase()}${parameters.length ? "(" + parameters.map(p => `${p} IN VARCHAR2`).join(", ") + ")" : ""} AS
BEGIN
    NULL;
END;`;
    const args = parameters.map(p => `@${p} nvarchar(100)`).join(", ");
    if (kind === "function")
        return `CREATE OR ALTER FUNCTION ${quotedSchema}${safe}(${args}) RETURNS TABLE AS RETURN
    SELECT 'Hello' AS Message;`;
    return `CREATE OR ALTER PROCEDURE ${quotedSchema}${safe}${args ? " " + args : ""} AS
BEGIN
    SET NOCOUNT ON;
    SELECT 'Hello' AS Message;
END;`;
}

/** Procedure editor within the AppBlocks Code workspace. */
export class ProceduresWorkspace extends UmbLitElement {
    static properties = {
        state: { state: true }, draft: { state: true }, code: { state: true },
        error: { state: true }, result: { state: true }, busy: { state: true },
        usages: { state: true }, testing: { state: true }, testArguments: { state: true },
        testAs: { state: true }, testGroups: { state: true }, importing: { state: true },
        importConnection: { state: true }, imports: { state: true }, selectedImport: { state: true }, importLoaded: { state: true },
        dirty: { state: true }, registerPath: { type: String }, sourceHash: { state: true },
        selectedState: { state: true }, registering: { state: true }, routeEnabled: { state: true }
        , initialName: { type: String }, nameLimit: { state: true }, sqlKind: { state: true }, actionPanel: { state: true },
        selectedError: { state: true }, actionName: { state: true }, updateReferences: { state: true }
    };

    static styles = css`
        :host { display:block; color:var(--uui-color-text); }
        * { box-sizing:border-box; }
        section { border-bottom:1px solid var(--uui-color-border); padding:12px 0; }
        h2 { font-size:16px; margin:0 0 8px; }
        p { line-height:1.5; color:var(--uui-color-text-alt); }
        label { display:block; margin:10px 0 4px; font-weight:600; }
        input, select, textarea, button {
            font:inherit; color:inherit; background:var(--uui-color-surface);
            border:1px solid var(--uui-color-border); border-radius:4px; padding:8px;
        }
        input:not([type=checkbox]), select, textarea { width:100%; max-width:560px; }
        button { cursor:pointer; margin:4px; }
        button.primary { background:var(--uui-color-interactive); color:var(--uui-color-interactive-contrast); }
        button:disabled { opacity:.55; cursor:default; }
        umb-code-editor { height:45vh; min-height:260px; border:1px solid var(--uui-color-border); }
        .error { color:var(--uui-color-danger); }
        .actions { display:flex; flex-wrap:wrap; gap:4px; margin:8px 0; }
        .choice { font-weight:normal; display:flex; align-items:center; gap:8px; }
        .panel { padding:12px; background:var(--uui-color-surface-alt); margin:12px 0; }
        pre { white-space:pre-wrap; overflow-wrap:anywhere; }
    `;

    connectedCallback() {
        super.connectedCallback();
        void this.initialize();
    }

    async initialize() {
        await this.request("");
        if (this.initialName) {
            const match = this.state?.entries?.find(e => e.definition.name === this.initialName);
            if (match) await this.open(match);
            return;
        }
        if (!this.registerPath || !this.state) return;
        const file = await appBlocksRequest("code/file?path=" + encodeURIComponent(this.registerPath));
        const name = this.registerPath.split("/").at(-1).replace(/\.cs$/, "");
        this.draft = { ...blank(), name, codePath: this.registerPath };
        this.code = file.content;
        this.editRevision = this.state.revision;
        this.baselineState = this.state;
        this.registering = true;
        this.dirty = true;
    }

    async request(path, body) {
        this.busy = true;
        this.error = "";
        try {
            const response = await appBlocksRequest("procedures" + (path ? "/" + path : ""), body);
            if (Array.isArray(response?.entries)) {
                this.state = response;
                this.dispatchEvent(new CustomEvent("procedures-changed", { detail: response.entries, bubbles: true, composed: true }));
            }
            return response;
        } catch (error) {
            this.error = error.message;
        } finally {
            this.busy = false;
        }
    }

    canLeave() {
        return !this.dirty || confirm("Discard unsaved procedure changes?");
    }

    async open(entry, retry = true) {
        if (!this.canLeave()) return;
        const response = await this.request("source?name=" + encodeURIComponent(entry.definition.name));
        if (!response) return;
        if (response.revision !== this.state.revision) {
            const fresh = retry ? await this.request("") : undefined;
            const current = fresh?.entries?.find(e => e.definition.name === entry.definition.name);
            if (current) return this.open(current, false);
            this.error = "The procedure changed while opening. Refresh and try again.";
            return;
        }
        this.draft = { ...entry.definition };
        this.code = response.code ?? "";
        this.sourceHash = response.sourceSha256;
        this.editRevision = response.revision;
        this.baseline = entry.definition;
        this.baselineState = this.state;
        this.selectedState = entry.state;
        this.selectedError = entry.error;
        this.routeEnabled = !!entry.definition.route;
        this.registering = false;
        this.dirty = false;
        this.result = undefined;
        this.usages = undefined;
        this.testing = false;
        this.testAs = "Administrator";
        this.testGroups = [];
        this.testArguments = "{}";
        this.importing = false;
        this.actionPanel = undefined;
        this.sqlKind = entry.definition.objectKind === "PROCEDURE" ? "procedure" : "function";
        await this.loadLimit();
    }

    create() {
        if (!this.canLeave()) return;
        const connection = this.state.connections.find(c => c.provider?.toLowerCase() !== "sqlite");
        const useCSharp = this.state.canCompile || !connection;
        this.draft = {
            ...blank(), location: useCSharp ? "CSharp" : "Database",
            connection: useCSharp ? null : connection?.name
        };
        this.code = useCSharp ? csharpTemplate("") : sqlTemplate(connection?.provider, "");
        this.generated = this.code;
        this.sqlKind = "function";
        this.actionPanel = undefined;
        this.dirty = true;
        this.registering = false;
        this.sourceHash = undefined;
        this.editRevision = this.state.revision;
        this.baseline = undefined;
        this.baselineState = this.state;
        this.selectedState = undefined;
        this.routeEnabled = false;
        this.result = this.usages = undefined;
        this.testing = this.importing = false;
        void this.loadLimit();
    }

    change(key, value) {
        const previous = this.draft;
        const wasGenerated = this.code === this.generated && !this.selectedState && !this.registering;
        this.draft = { ...previous, [key]: value };
        this.dirty = true;
        if (key === "route") {
            this.draft = {
                ...this.draft, route: value || null,
                method: value ? previous.method ?? "GET" : null,
                callers: value ? previous.callers ?? "SignedIn" : previous.callers
            };
        }
        if (key === "location") {
            const connection = this.state.connections.find(c => c.provider?.toLowerCase() !== "sqlite");
            this.draft = { ...this.draft, connection: value === "Database" ? connection?.name : null };
            this.loadLimit();
        }
        if (key === "connection") {
            this.loadLimit();
        }
        if (wasGenerated && ["name", "route", "location", "connection", "schema"].includes(key)) this.code = this.generated = this.template();
    }

    get connection() { return this.state?.connections.find(c => c.name === this.draft?.connection); }
    template() {
        return this.draft.location === "CSharp" ? csharpTemplate(this.draft.name, this.draft.route)
            : sqlTemplate(this.connection?.provider?.toLowerCase(), this.draft.name, this.draft.route, this.sqlKind, this.draft.schema?.trim());
    }
    async loadLimit() {
        const request = this.limitRequest = (this.limitRequest ?? 0) + 1;
        this.nameLimit = 63;
        if (this.draft?.location !== "Database" || !this.connection?.provider?.toLowerCase().startsWith("oracle")) return;
        this.nameLimit = 30;
        try {
            const result = await appBlocksRequest("procedures/limit?connection=" + encodeURIComponent(this.draft.connection));
            if (request === this.limitRequest && Number.isInteger(result?.limit)) this.nameLimit = Math.min(63, result.limit);
        } catch { /* Keep the conservative Oracle limit. */ }
    }
    get nameProblem() {
        const name = this.draft?.name ?? "";
        if (!/^[A-Za-z][A-Za-z0-9_]*$/.test(name) || name.length > (this.nameLimit ?? 63) || keywords.has(name))
            return `Use a non-keyword identifier beginning with a letter, up to ${this.nameLimit ?? 63} characters.`;
        if (this.state?.entries.some(e => e.definition.name.toLowerCase() === name.toLowerCase() && e.definition.name !== this.baseline?.name))
            return "A procedure with this name already exists.";
        return "";
    }
    get settingProblem() {
        const d = this.draft;
        if (!d) return "";
        if (this.routeEnabled && !d.route?.trim()) return "Enter a route or turn off the HTTP route.";
        if (this.routeEnabled && d.callers === "MemberGroups" && !d.memberGroups?.length) return "Choose at least one Member group.";
        if (this.routeEnabled && d.method === "POST" && d.callers === "Anonymous" && !d.allowAnonymousPost)
            return "Confirm that anonymous visitors may POST to this route.";
        if (!Number.isInteger(d.maxRows) || d.maxRows < 1 || d.maxRows >= 2147483647) return "Enter a positive maximum row count below 2147483647.";
        return "";
    }
    get target() {
        const d = this.draft;
        if (!d) return "";
        if (d.location === "CSharp") return d.codePath || `Procedures/${d.name || "NewProcedure"}.cs`;
        const provider = this.connection?.provider?.toLowerCase();
        const raw = d.name || "";
        const name = provider?.startsWith("oracle") ? raw.toUpperCase() : provider === "postgres" ? raw.toLowerCase() : raw;
        return [d.connection, d.schema, name || "NewProcedure"].filter(Boolean).join(".");
    }
    get previousTarget() {
        const d = this.baseline;
        return d?.location === "CSharp" ? d.codePath : [d?.connection, d?.schema, d?.objectName ?? d?.name].filter(Boolean).join(".");
    }
    get routePreview() {
        return `${pathBase}${this.state?.basePath ?? "/api/data"}/${(this.draft?.route ?? "").replace(/^[/]+/, "")}`;
    }
    regenerate() {
        if (this.code && !confirm("Replace the editor contents with the starter template?")) return;
        this.code = this.generated = this.template();
        this.dirty = true;
    }

    async save() {
        const response = await this.request(this.registering ? "register" : "save", {
            revision: this.editRevision ?? this.state.revision, definition: this.draft, name: this.draft.name,
            code: this.code, expectedSourceSha256: this.sourceHash
        });
        if (response?.entries) {
            this.dirty = false;
            this.result = "Saved.";
            const entry = response.entries.find(e => e.definition.name === this.draft.name);
            if (entry) await this.open(entry);
            this.result = "Saved.";
        }
        else if (this.draft.location === "Database") await this.refreshFailedDeployment();
    }

    async refreshFailedDeployment() {
        const error = this.error;
        try {
            const fresh = await appBlocksRequest("procedures");
            const current = fresh.entries.find(entry => entry.definition.name === this.draft.name)?.definition;
            const stable = definition => {
                if (!definition) return undefined;
                const { pendingSource, updatedBy, updatedAt, ...rest } = definition;
                return JSON.stringify(rest);
            };
            const others = state => JSON.stringify(state.entries
                .filter(entry => entry.definition.name !== this.draft.name)
                .map(entry => entry.definition).sort((a, b) => a.name.localeCompare(b.name)));
            // Adopt the revision only when the saved failed source is ours and no other entry changed.
            const ownFailure = current?.pendingSource === this.code
                && (!this.baseline || stable(current) === stable(this.baseline))
                && others(fresh) === others(this.baselineState ?? this.state);
            if (ownFailure) {
                this.state = fresh;
                this.editRevision = fresh.revision;
                this.baseline = current;
                this.baselineState = fresh;
            }
        } catch { /* Preserve the original deployment error and revision. */ }
        finally { this.error = error; }
    }

    async runTest() {
        if (this.dirty && !confirm("Test runs the saved procedure against the live site. Unsaved changes will be ignored. Continue?")) return;
        if (!confirm("Testing executes the saved procedure against the live site and may write data. Continue?")) return;
        try {
            const args = JSON.parse(this.testArguments || "{}");
            this.result = JSON.stringify(await this.request("test", {
                name: this.draft.name, arguments: args, testAs: this.testAs || "Administrator",
                groups: this.testGroups ?? []
            }), null, 2);
        } catch (error) {
            this.error = error.message;
        }
    }

    async remove() {
        const confirmation = this.actionName;
        if (confirmation !== this.draft.name) return;
        const response = await this.request("delete", {
            revision: this.editRevision ?? this.state.revision, name: this.draft.name, confirmation,
            expectedSourceSha256: this.sourceHash, removeOnly: ["Missing", "NotDeployed"].includes(this.selectedState)
        });
        if (response?.entries) {
            this.draft = undefined;
            this.dirty = false;
            this.actionPanel = undefined;
        }
    }

    async rename() {
        const newName = this.actionName;
        if (!this.validNewName(newName)) return;
        const updateReferences = this.updateReferences;
        const response = await this.request("rename", {
            revision: this.editRevision ?? this.state.revision, name: this.draft.name, newName, updateReferences,
            expectedSourceSha256: this.sourceHash, usages: this.usages ?? []
        });
        if (response?.entries) {
            this.dirty = false;
            const entry = response.entries.find(e => e.definition.name === newName);
            if (entry) await this.open(entry);
        }
    }

    async loadUsages() {
        this.usages = await this.request("usages?name=" + encodeURIComponent(this.draft.name));
    }

    async recover(action) {
        if (!confirm(action === "overwrite" ? "Replace the database routine with the saved source?" : "Import the current database definition?")) return;
        const response = await this.request(action, {
            revision: this.editRevision ?? this.state.revision, name: this.draft.name, definition: this.draft,
            expectedSourceSha256: this.sourceHash, code: this.code, targets: this.targets([this.draft.name])
        });
        const entry = response?.entries?.find(e => e.definition.name === this.draft.name);
        if (entry) await this.open(entry);
    }

    async deployAll() {
        const response = await this.request("deploy-all", { revision: this.state.revision, targets: this.targets() });
        if (response?.outcomes) this.result = response.outcomes.join("\n");
        if (response?.entries) this.actionPanel = undefined;
    }

    targets(names) {
        return Object.fromEntries((this.state.entries ?? []).filter(e => !names || names.includes(e.definition.name))
            .map(e => [e.definition.name, e.revision]));
    }

    async previewAction(action) {
        this.actionPanel = action;
        this.actionName = action === "rename" ? this.draft.name : "";
        this.updateReferences = true;
        this.usages = undefined;
        if (action !== "deploy-all") await this.loadUsages();
    }

    async loadImports() {
        this.importing = true;
        this.importConnection = this.state.connections.find(c => c.provider?.toLowerCase() !== "sqlite")?.name;
        this.imports = [];
        this.selectedImport = "";
        this.importLoaded = false;
    }

    async findImports() {
        this.imports = await this.request("import?connection=" + encodeURIComponent(this.importConnection));
        this.selectedImport = "";
        this.importLoaded = Array.isArray(this.imports);
    }

    async importRoutine() {
        const definition = this.imports?.find(e => this.importKey(e) === this.selectedImport);
        if (!definition || !this.canLeave()) return;
        const response = await this.request("import", { revision: this.state.revision, definition,
            targets: this.targets([definition.name]) });
        if (response?.entries) {
            this.dirty = false;
            const entry = response.entries.find(e => e.definition.name === definition.name);
            if (entry) await this.open(entry);
        }
    }

    importKey(entry) { return JSON.stringify([entry.schema ?? "", entry.name]); }
    validNewName(name) {
        return /^[A-Za-z][A-Za-z0-9_]*$/.test(name ?? "") && name.length <= (this.nameLimit ?? 63) && !keywords.has(name)
            && !this.state.entries.some(e => e.definition.name.toLowerCase() === name.toLowerCase());
    }

    field(label, key, type = "text") {
        return html`<label>${label}
            <input type=${type} ?disabled=${!!this.selectedState && (key === "name" || key === "schema" && this.baseline?.location === "Database")} .value=${String(this.draft[key] ?? "")}
                @input=${event => this.change(key, type === "number" ? Number(event.target.value) : event.target.value)}>
        </label>`;
    }

    select(label, key, choices) {
        return html`<label>${label}
            <select ?disabled=${key === "connection" && this.baseline?.location === "Database"} @change=${event => this.change(key, event.target.value || null)}>
                ${choices.map(([value, title]) => html`<option value=${value}
                    ?selected=${(this.draft[key] ?? "") === value}>${title}</option>`)}
            </select>
        </label>`;
    }

    groups(selected, onChange) {
        return html`${this.state.groups.map(group => html`<label class="choice">
            <input type="checkbox" .checked=${selected.includes(group)} @change=${event =>
                onChange(event.target.checked ? [...selected, group] : selected.filter(g => g !== group))}>
            ${group}</label>`)}`;
    }

    renderImport() {
        return html`<section class="panel"><h2>Import from database</h2>
            <label>Connection <select @change=${event => {
                this.importConnection = event.target.value;
                this.imports = [];
                this.selectedImport = "";
                this.importLoaded = false;
            }}>
                ${this.state.connections.filter(c => c.provider?.toLowerCase() !== "sqlite").map(c =>
                    html`<option value=${c.name} ?selected=${c.name === this.importConnection}>${c.label}</option>`)}
            </select></label>
            <button @click=${this.findImports}>Find routines</button>
            ${this.importLoaded && !this.imports?.length ? html`<p>No unregistered routines were found.</p>` : ""}
            ${this.imports?.length ? html`<label>Routine <select @change=${event => this.selectedImport = event.target.value}>
                <option value="">Choose a routine</option>
                ${this.imports.map(e => html`<option value=${this.importKey(e)}>${[e.schema, e.name].filter(Boolean).join(".")}</option>`)}
            </select></label>` : ""}
            <button ?disabled=${!this.selectedImport} @click=${this.importRoutine}>Import</button>
            <button @click=${() => this.importing = false}>Cancel</button>
        </section>`;
    }

    renderTest() {
        return html`<section class="panel"><h2>Test saved procedure</h2>
            <p>This executes live code and may change data.</p>
            <label>Run as <select @change=${event => this.testAs = event.target.value}>
                ${[["Administrator", "Current administrator"], ["Anonymous", "Anonymous"], ["MemberGroups", "Member with selected groups"]].map(([value, label]) => html`<option value=${value}
                    ?selected=${(this.testAs ?? "Administrator") === value}>${label}</option>`)}
            </select></label>
            ${this.testAs === "MemberGroups" ? this.groups(this.testGroups ?? [], value => this.testGroups = value) : ""}
            <label>Arguments as JSON <textarea rows="5" .value=${this.testArguments ?? "{}"}
                @input=${event => this.testArguments = event.target.value}></textarea></label>
            <button ?disabled=${this.busy} @click=${this.runTest}>Run live test</button>
            <button @click=${() => this.testing = false}>Close</button>
        </section>`;
    }

    renderUsages() {
        if (this.usages === undefined) return this.error
            ? html`<p>Could not load usages.</p><button @click=${this.loadUsages}>Retry</button>`
            : html`<p>Loading usages…</p>`;
        if (!this.usages?.length) return html`<p>No referencing content was found.</p>`;
        return html`<ul>${this.usages.map(usage => html`<li>
            <a href=${`${backofficePath}/section/content/workspace/document/edit/${usage.key}`} target="_blank" rel="noopener">${usage.name}</a>
            · ${usage.operation} · ${usage.direct ? "Direct" : "Indirect"}${usage.trashed ? " · Recycle bin" : ""}
        </li>`)}</ul>`;
    }

    renderAction() {
        if (!this.actionPanel) return "";
        if (this.actionPanel === "deploy-all") {
            const candidates = this.state.entries.filter(e => e.definition.location === "Database"
                && ["Drifted", "Missing"].includes(e.state) && !e.definition.pendingSource);
            return html`<section class="panel"><h2>Deploy saved database procedures</h2>
                <p>These objects will be replaced or recreated from their saved source.</p>
                ${candidates.length ? html`<ul>${candidates.map(e => html`<li>${e.definition.name} · ${e.state}</li>`)}</ul>` : html`<p>No procedures need deployment.</p>`}
                <button ?disabled=${this.busy || !candidates.length} @click=${this.deployAll}>Deploy listed procedures</button>
                <button @click=${() => this.actionPanel = undefined}>Cancel</button>
            </section>`;
        }
        const rename = this.actionPanel === "rename", remove = this.actionPanel === "delete";
        return html`<section class="panel"><h2>${rename ? "Rename procedure" : remove ? "Delete procedure" : "Used by"}</h2>
            ${this.renderUsages()}
            ${rename ? html`<label>New name <input .value=${this.actionName ?? ""} @input=${e => this.actionName = e.target.value}></label>
                <label class="choice"><input type="checkbox" .checked=${this.updateReferences} @change=${e => this.updateReferences = e.target.checked}>Update referencing content</label>
                <p>The old implementation is removed after the replacement is ready. Check any cleanup warning if the operation stops.</p>
                <button ?disabled=${this.busy || !this.usages || !this.validNewName(this.actionName)} @click=${this.rename}>Confirm rename</button>` : ""}
            ${remove ? html`<p>References will become unavailable. Type ${this.draft.name} to confirm deletion.</p>
                <label>Confirm name <input .value=${this.actionName ?? ""} @input=${e => this.actionName = e.target.value}></label>
                <button ?disabled=${this.busy || !this.usages || this.actionName !== this.draft.name} @click=${this.remove}>Confirm delete</button>` : ""}
            <button @click=${() => this.actionPanel = undefined}>Close</button>
        </section>`;
    }

    renderParameters() {
        const parameters = this.baseline?.parameters ?? [];
        return html`<section><h2>Saved parameters</h2>
            ${parameters.length ? html`<table><thead><tr><th>Name</th><th>Source</th><th>Kind</th><th>Direction</th><th>Required</th><th>Default</th></tr></thead>
                <tbody>${parameters.map(p => html`<tr><td>${p.name}</td><td>${p.source}</td><td>${p.kind}</td>
                    <td>${p.direction}</td><td>${p.required ? "Yes" : "No"}</td><td>${p.hasDefault ? "Yes" : "No"}</td></tr>`)}</tbody></table>`
                : html`<p>No saved parameters.</p>`}
        </section>`;
    }

    render() {
        const draft = this.draft;
        if (!this.state) return html`<p role="status">${this.error || "Loading procedures…"}</p>`;
        const editable = !this.state.readOnly && !this.busy;
        const hasDatabase = this.state.connections.some(c => c.provider?.toLowerCase() !== "sqlite");
        return html`
            ${this.error ? html`<p class="error" role="alert">${this.error}</p>` : ""}
            <section><h2>Procedures</h2>
                <div class="actions">
                    <button class="primary" ?disabled=${!editable || !this.state.canCompile && !hasDatabase} @click=${this.create}>New procedure</button>
                    <button ?disabled=${!editable || !hasDatabase} @click=${this.loadImports}>Import from database</button>
                    <button ?disabled=${!editable} @click=${() => this.previewAction("deploy-all")}>Deploy all</button>
                    <button ?disabled=${!editable} @click=${() => this.request("rebuild", { revision: this.state.revision })}>Rebuild usages</button>
                    <button @click=${() => this.request("")}>Refresh</button>
                </div>
                ${this.state.reason ? html`<p>${this.state.reason}</p>` : ""}
                ${!this.state.canCompile && !hasDatabase ? html`<p>Enable C# compilation or configure a supported database connection to create a procedure.</p>` : ""}
                ${this.state.problems?.length ? html`<ul class="error" role="alert">${this.state.problems.map(problem => html`<li>${problem}</li>`)}</ul>` : ""}
            </section>
            ${this.result ? html`<pre role="status">${this.result}</pre>` : ""}
            ${this.importing ? this.renderImport() : ""}
            ${this.actionPanel === "deploy-all" ? this.renderAction() : ""}
            ${draft ? html`
                <section><h2>1. Name</h2>${this.field("Procedure name", "name")}
                    ${this.nameProblem ? html`<p class="error" role="status">${this.nameProblem}</p>` : ""}
                    ${this.selectedState ? html`<p>State · ${this.selectedState}</p>` : ""}
                    ${this.selectedError ? html`<p class="error" role="alert">${this.selectedError}</p>` : ""}
                </section>
                <section><h2>2. API</h2>
                    <label class="choice"><input type="checkbox" .checked=${this.routeEnabled ?? false}
                        @change=${event => {
                            this.routeEnabled = event.target.checked;
                            if (!this.routeEnabled) this.change("route", "");
                            else {
                                this.change("callers", this.draft.callers ?? "SignedIn");
                            }
                        }}>Expose an HTTP route</label>
                    ${this.routeEnabled ? this.field("Route", "route") : ""}
                    ${draft.route ? this.select("Method", "method", [["GET", "GET"], ["POST", "POST"]]) : ""}
                    ${draft.route ? html`<p><strong>${draft.method ?? "GET"}</strong> ${this.routePreview}</p>` : ""}
                    ${this.routeEnabled ? this.select("Callers", "callers", [["SignedIn", "Signed in"],
                        ["Anonymous", "Anonymous"], ["MemberGroups", "Member groups"]]) : ""}
                    ${draft.callers === "MemberGroups" ? this.groups(draft.memberGroups ?? [], value => this.change("memberGroups", value)) : ""}
                    ${draft.method === "POST" && draft.callers === "Anonymous" ? html`<label class="choice">
                        <input type="checkbox" .checked=${draft.allowAnonymousPost}
                            @change=${event => this.change("allowAnonymousPost", event.target.checked)}>Allow anonymous POST</label>` : ""}
                    ${this.select("Response", "response", ["Auto", "Collection", "Single", "None"].map(x => [x, x]))}
                    ${this.field("Maximum rows", "maxRows", "number")}
                    ${this.settingProblem ? html`<p class="error" role="status">${this.settingProblem}</p>` : ""}
                </section>
                <section><h2>3. Location</h2>
                    ${this.select("Location", "location", [
                        ...(this.state.canCompile || draft.location === "CSharp" ? [["CSharp", "C#"]] : []),
                        ...(this.state.connections.some(c => c.provider?.toLowerCase() !== "sqlite") ? [["Database", "Database"]] : [])
                    ])}
                    ${draft.location === "Database" ? html`
                        ${this.select("Connection", "connection", this.state.connections
                            .filter(c => c.provider?.toLowerCase() !== "sqlite").map(c => [c.name, c.label]))}
                        ${this.field("Schema (optional)", "schema")}
                    ` : ""}
                    <p>Target · <code>${this.target}</code></p>
                    ${this.baseline && this.baseline.location !== draft.location ? html`<p class="error">Changing location leaves <code>${this.previousTarget}</code> in place. Remove it after verifying the new target.</p>` : ""}
                </section>
                <section><h2>4. Code</h2>
                    ${draft.location === "Database" && !this.connection?.provider?.toLowerCase().startsWith("oracle") ? html`
                        <label>Starter type <select @change=${event => {
                            this.sqlKind = event.target.value;
                            if (!this.selectedState && this.code === this.generated) this.code = this.generated = this.template();
                        }}>
                            ${["function", "procedure"].map(kind => html`<option value=${kind} ?selected=${this.sqlKind === kind}>${kind === "function" ? "Table-valued function" : "Procedure"}</option>`)}
                        </select></label>` : ""}
                    <button ?disabled=${!editable} @click=${this.regenerate}>Generate starter</button>
                    <umb-code-editor language=${draft.location === "CSharp" ? "csharp" : "sql"}
                        .code=${this.code ?? ""} ?readonly=${!editable || draft.location === "CSharp" && !this.state.canCompile}
                        @input=${event => { this.code = event.target.code; this.dirty = true; }}></umb-code-editor>
                    <div class="actions">
                        <button class="primary" ?disabled=${!editable || !this.dirty || !!this.nameProblem || !!this.settingProblem || draft.location === "CSharp" && !this.state.canCompile} @click=${this.save}>Save</button>
                        <button ?disabled=${!editable || this.dirty} @click=${() => this.testing = !this.testing}>Test live</button>
                        <button ?disabled=${!editable || this.dirty} @click=${() => this.previewAction("rename")}>Rename</button>
                        <button ?disabled=${!editable || this.dirty} @click=${() => this.previewAction("delete")}>Delete</button>
                        <button ?disabled=${this.dirty} @click=${() => this.previewAction("usages")}>Used by</button>
                        ${["Drifted", "Invalid", "Missing", "NotDeployed"].includes(this.selectedState) && draft.location === "Database" ? html`
                            <button ?disabled=${!editable || this.dirty} @click=${() => this.recover("overwrite")}>Overwrite database</button>
                            ${this.selectedState !== "Missing" && this.selectedState !== "NotDeployed" ? html`<button ?disabled=${!editable || this.dirty} @click=${() => this.recover("import")}>Import current definition</button>` : ""}
                        ` : ""}
                    </div>
                    ${draft.pendingSource ? html`<p class="error">A previous deployment failed. The editor shows the pending source. Save to retry.</p>` : ""}
                    ${this.testing ? this.renderTest() : ""}
                </section>
                ${this.actionPanel !== "deploy-all" ? this.renderAction() : ""}
                ${this.selectedState ? this.renderParameters() : ""}
            ` : ""}
        `;
    }
}

customElements.define("appblocks-procedures", ProceduresWorkspace);
