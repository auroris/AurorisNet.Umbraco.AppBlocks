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

const responseHints = {
    Auto: "Objects return a single JSON value, sequences return { items: [...] }, and empty writes return 204.",
    Collection: "Always wraps returned rows under { items: [...] }.",
    Single: "Returns the first row as a JSON object, or 404 when no row is returned.",
    None: "Discards any body and returns HTTP 204 No Content."
};

function stateTone(state) {
    if (state === "Ready") return "ok";
    if (state === "Drifted") return "warn";
    return state ? "failed" : "";
}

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

/** Dedicated Procedures tab view within the AppBlocks Code workspace. */
export class ProceduresWorkspace extends UmbLitElement {
    static properties = {
        state: { state: true }, draft: { state: true }, code: { state: true },
        error: { state: true }, result: { state: true }, testResult: { state: true }, busy: { state: true },
        usages: { state: true }, testing: { state: true }, testArguments: { state: true },
        testAs: { state: true }, testGroups: { state: true }, importing: { state: true },
        importConnection: { state: true }, imports: { state: true }, selectedImport: { state: true }, importLoaded: { state: true },
        importFilter: { state: true }, directoryFilter: { state: true }, dirty: { state: true }, registerPath: { type: String }, sourceHash: { state: true },
        selectedState: { state: true }, registering: { state: true }, routeEnabled: { state: true },
        initialName: { type: String }, nameLimit: { state: true }, sqlKind: { state: true }, actionPanel: { state: true },
        selectedError: { state: true }, actionName: { state: true }, updateReferences: { state: true },
        replacementPreview: { state: true }, observedTarget: { state: true }
    };

    static styles = css`
        :host { display:block; color:var(--uui-color-text); }
        * { box-sizing:border-box; }
        h2 { font-size:18px; margin:0; }
        .step-section h2, .panel h2 { font-size:15px; }
        h3 { font-size:14px; margin:14px 0 6px; }
        p { line-height:1.55; color:var(--uui-color-text-alt); margin:6px 0; }
        .hint { font-size:12px; color:var(--uui-color-text-alt); margin:4px 0 0; }
        label { display:block; margin:10px 0 4px; font-weight:600; font-size:13px; }
        label > input:not([type=checkbox]), label > select, label > textarea { margin-top:4px; }
        input, select, textarea, button {
            font:inherit; color:inherit; background:var(--uui-color-surface);
            border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius, 4px); padding:8px 10px;
        }
        input:not([type=checkbox]), select, textarea { width:100%; max-width:560px; display:block; }
        input[type=checkbox] { width:auto; padding:0; }
        textarea { font-family:ui-monospace,monospace; font-size:13px; }
        button { cursor:pointer; padding:8px 14px; transition:border-color .12s, background .12s; }
        button:hover:not(:disabled) { border-color:var(--uui-color-interactive); background:var(--uui-color-surface-emphasis, var(--uui-color-surface-alt)); }
        button.primary { background:var(--uui-color-interactive); border-color:var(--uui-color-interactive); color:var(--uui-color-interactive-contrast); font-weight:600; }
        button.primary:hover:not(:disabled) { background:var(--uui-color-interactive-emphasis, var(--uui-color-interactive)); }
        button.danger { background:var(--uui-color-danger); border-color:var(--uui-color-danger); color:var(--uui-color-danger-contrast); font-weight:600; }
        button.subtle { padding:5px 11px; font-size:12px; }
        button:disabled { opacity:.55; cursor:default; }
        :focus-visible { outline:2px solid var(--uui-color-focus); outline-offset:2px; }
        .header-bar { display:flex; flex-wrap:wrap; align-items:flex-start; justify-content:space-between; gap:12px; padding-bottom:14px; border-bottom:1px solid var(--uui-color-border); margin-bottom:16px; }
        .header-bar p { margin:4px 0 0; }
        .actions { display:flex; flex-wrap:wrap; gap:8px; align-items:center; margin:10px 0; }
        .header-bar .actions { margin:0; }
        .directory-toolbar { display:flex; flex-wrap:wrap; align-items:center; justify-content:space-between; gap:10px; margin-bottom:10px; }
        .directory-filter { max-width:300px; }
        .banner { padding:12px 16px; border-left:3px solid; border-radius:var(--uui-border-radius, 4px); background:var(--uui-color-surface-alt); margin:10px 0; line-height:1.5; }
        .banner.error { color:var(--uui-color-danger); border-left-color:var(--uui-color-danger); }
        .banner.notice { color:var(--uui-color-positive); border-left-color:var(--uui-color-positive); }
        .banner.warn { border-left-color:var(--uui-color-warning); }
        .error-text { color:var(--uui-color-danger); font-size:13px; margin:6px 0 0; }
        .step-section { border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius, 4px); padding:16px 18px; margin:14px 0; background:var(--uui-color-surface); }
        .step-header { display:flex; align-items:center; justify-content:space-between; gap:12px; flex-wrap:wrap; margin-bottom:10px; }
        .grid-2 { display:grid; grid-template-columns:repeat(auto-fit, minmax(210px, 1fr)); gap:8px 16px; max-width:720px; align-items:start; }
        .grid-2 input:not([type=checkbox]), .grid-2 select { max-width:none; }
        .route-preview { display:inline-flex; align-items:center; gap:8px; padding:7px 12px; margin:8px 0 4px; background:var(--uui-color-surface-alt); border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius, 4px); font-size:13px; max-width:100%; overflow-wrap:anywhere; }
        .route-preview code, .target-bar code { font-family:ui-monospace,monospace; font-size:13px; }
        .target-bar { display:inline-flex; align-items:center; gap:8px; padding:6px 12px; margin-top:10px; background:var(--uui-color-surface-alt); border-radius:var(--uui-border-radius, 4px); font-size:13px; }
        .choice { font-weight:normal; display:inline-flex; align-items:center; gap:8px; cursor:pointer; margin:8px 0; }
        .groups-grid { display:grid; grid-template-columns:repeat(auto-fill, minmax(170px, 1fr)); gap:4px 12px; padding:10px 12px; margin:6px 0; border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius, 4px); background:var(--uui-color-surface-alt); max-width:720px; }
        .groups-grid .choice { margin:3px 0; }
        .badge { display:inline-flex; align-items:center; font-size:11px; font-weight:600; line-height:1.2; border-radius:999px; padding:3px 9px; background:var(--uui-color-surface-alt); color:var(--uui-color-text); white-space:nowrap; }
        .badge.ok { background:var(--uui-color-positive); color:var(--uui-color-positive-contrast); }
        .badge.warn { background:var(--uui-color-warning); color:var(--uui-color-warning-contrast); }
        .badge.failed { background:var(--uui-color-danger); color:var(--uui-color-danger-contrast); }
        .badge.method { background:var(--uui-color-interactive); color:var(--uui-color-interactive-contrast); border-radius:4px; letter-spacing:.03em; }
        .draft-header { display:flex; align-items:center; justify-content:space-between; flex-wrap:wrap; gap:10px; padding:0 0 14px; border-bottom:1px solid var(--uui-color-border); margin-bottom:14px; }
        .draft-title { display:flex; align-items:center; gap:8px; flex-wrap:wrap; font-weight:600; font-size:16px; }
        .code-toolbar { display:flex; flex-wrap:wrap; align-items:flex-end; justify-content:space-between; gap:10px; margin-bottom:10px; }
        .code-toolbar label { margin:0; min-width:210px; }
        umb-code-editor { display:block; height:48vh; min-height:300px; border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius, 4px); overflow:hidden; }
        .panel { padding:16px 18px; background:var(--uui-color-surface-alt); border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius, 4px); margin:12px 0; }
        .panel-header { display:flex; align-items:center; justify-content:space-between; gap:10px; margin-bottom:8px; }
        .usage-list { list-style:none; padding:0; margin:10px 0; display:grid; gap:6px; }
        .usage-item { display:flex; flex-wrap:wrap; align-items:center; gap:8px; padding:8px 12px; background:var(--uui-color-surface); border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius, 4px); font-size:13px; }
        .usage-item a { color:var(--uui-color-interactive); font-weight:600; text-decoration:none; }
        .usage-item a:hover { text-decoration:underline; }
        table { width:100%; border-collapse:collapse; font-size:13px; margin-top:8px; }
        th { text-align:left; font-size:12px; color:var(--uui-color-text-alt); font-weight:600; }
        th, td { padding:10px; border-bottom:1px solid var(--uui-color-border); vertical-align:middle; }
        td button.link { border:0; background:none; padding:0; color:var(--uui-color-interactive); font-weight:600; text-align:left; }
        td button.link:hover { text-decoration:underline; background:none; }
        pre.code-output { overflow:auto; padding:14px 16px; background:#202331; color:#e6e8f0; border-radius:6px; font:12px/1.6 ui-monospace,monospace; white-space:pre-wrap; overflow-wrap:anywhere; max-height:42vh; margin:10px 0 0; }
        .test-output { margin-top:12px; padding-top:12px; border-top:1px solid var(--uui-color-border); }
        .param-inputs { display:grid; grid-template-columns:repeat(auto-fit, minmax(200px, 1fr)); gap:8px 14px; margin:10px 0; max-width:720px; }
        .param-inputs input { max-width:none; }
        .empty-state { padding:28px 20px; border:1px dashed var(--uui-color-border); border-radius:var(--uui-border-radius, 4px); background:var(--uui-color-surface-alt); text-align:left; }
    `;

    #initializing = false;

    connectedCallback() {
        super.connectedCallback();
        void this.initialize();
    }

    updated(changed) {
        if (!this.state || this.#initializing) return;
        if (changed.has("registerPath") && this.registerPath) void this.startRegistration(this.registerPath);
        else if (changed.has("initialName") && this.initialName) {
            const match = this.state.entries?.find(e => e.definition.name === this.initialName);
            if (match && this.baseline?.name !== this.initialName) void this.open(match);
        }
    }

    notifySelection(name) {
        this.dispatchEvent(new CustomEvent("procedure-selected", { detail: { name }, bubbles: true, composed: true }));
    }

    async initialize() {
        this.#initializing = true;
        try {
            await this.request("");
            if (!this.state) return;
            if (this.initialName) {
                const match = this.state.entries?.find(e => e.definition.name === this.initialName);
                if (match) await this.open(match);
                return;
            }
            if (this.registerPath) await this.startRegistration(this.registerPath);
            else this.receive();
        } finally {
            this.#initializing = false;
        }
    }

    async startRegistration(path) {
        if (!path || !this.state) return;
        const file = await appBlocksRequest("code/file?path=" + encodeURIComponent(path));
        const name = path.split("/").at(-1).replace(/\.cs$/, "");
        this.draft = { ...blank(), name, codePath: path };
        this.code = file.content;
        this.sourceHash = file.sourceSha256;
        this.editRevision = this.state.revision;
        this.baseline = undefined;
        this.baselineState = this.state;
        this.selectedState = undefined;
        this.selectedError = undefined;
        this.routeEnabled = false;
        this.result = this.testResult = this.usages = this.actionPanel = undefined;
        this.testing = this.importing = false;
        this.registering = true;
        this.dirty = true;
        this.notifySelection(undefined);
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

    closeDraft() {
        if (!this.canLeave()) return;
        this.draft = undefined;
        this.baseline = undefined;
        this.selectedState = undefined;
        this.selectedError = undefined;
        this.registering = false;
        this.dirty = false;
        this.testing = false;
        this.actionPanel = undefined;
        this.testResult = undefined;
        this.notifySelection(undefined);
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
        this.observedTarget = entry.observedTarget;
        this.replacementPreview = undefined;
        this.routeEnabled = !!entry.definition.route;
        this.registering = false;
        this.dirty = false;
        this.result = undefined;
        this.testResult = undefined;
        this.testConfirmed = false;
        this.usages = undefined;
        this.testing = false;
        this.testAs = "Administrator";
        this.testGroups = [];
        this.testArguments = "{}";
        this.importing = false;
        this.actionPanel = undefined;
        this.sqlKind = entry.definition.objectKind === "PROCEDURE" ? "procedure" : "function";
        this.notifySelection(entry.definition.name);
        await this.loadLimit();
    }

    create() {
        if (!this.canLeave()) return;
        const connection = this.state.connections.find(c => c.provider?.toLowerCase() !== "sqlite");
        const useCSharp = this.state.canCompile || !connection;
        this.draft = {
            ...blank(), location: useCSharp ? "CSharp" : "Database", method: "GET", callers: "SignedIn",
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
        this.selectedError = undefined;
        this.routeEnabled = true;
        this.observedTarget = this.replacementPreview = undefined;
        this.result = this.testResult = this.usages = undefined;
        this.testing = this.importing = false;
        this.notifySelection(undefined);
        void this.loadLimit();
    }

    /** Starts on the function that the SQL plugin made of a query. A data source is to call it, so it has no route. */
    receive() {
        const kept = sessionStorage.getItem("appblocks-new-procedure");
        if (!kept) return;
        sessionStorage.removeItem("appblocks-new-procedure");
        const { name, connection, code } = JSON.parse(kept);
        this.create();
        this.draft = { ...this.draft, name, connection, location: "Database", route: null, method: null, callers: null };
        this.routeEnabled = false;
        this.code = code;
        this.generated = undefined;
        void this.loadLimit();
    }

    change(key, value) {
        this.replacementPreview = undefined;
        const previous = this.draft;
        const wasGenerated = this.code === this.generated && !this.selectedState && !this.registering;
        this.draft = { ...previous, [key]: value };
        this.dirty = true;
        if (key === "name" && this.routeEnabled && (!previous.route || previous.route === previous.name?.toLowerCase())) {
            this.draft = { ...this.draft, route: value.toLowerCase() || null };
        }
        if (key === "route") {
            this.draft = {
                ...this.draft, route: value || null,
                method: this.routeEnabled ? previous.method ?? "GET" : null,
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
        if (d.callers === "MemberGroups" && !d.memberGroups?.length) return "Choose at least one Member group.";
        if (this.routeEnabled && !d.callers) return "Choose allowed callers for the HTTP route.";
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
        return [d.connection, d.schema?.trim(), name || "NewProcedure"].filter(Boolean).join(".");
    }
    get previousTarget() {
        const d = this.baseline;
        return d?.location === "CSharp" ? d.codePath : [d?.connection, d?.schema, d?.objectName ?? d?.name].filter(Boolean).join(".");
    }
    get routePreview() {
        return `${pathBase}${this.state?.basePath ?? "/api/data"}/${(this.draft?.route ?? "").replace(/^[/]+/, "")}`;
    }
    get canSave() {
        const editable = this.state && !this.state.readOnly && !this.busy;
        return !!(editable && this.draft && this.dirty && !this.nameProblem && !this.settingProblem
            && !(this.draft.location === "CSharp" && !this.state.canCompile));
    }
    regenerate() {
        if (this.code && !confirm("Replace the editor contents with the starter template?")) return;
        this.replacementPreview = undefined;
        this.code = this.generated = this.template();
        this.dirty = true;
    }

    async save() {
        if (!this.canSave) return;
        const operation = this.registering ? "register" : "save";
        const body = {
            revision: this.editRevision ?? this.state.revision, definition: this.draft, name: this.draft.name,
            code: this.code, expectedSourceSha256: this.sourceHash
        };
        return this.submit(operation, body);
    }

    async submit(operation, body) {
        const response = await this.request(operation, body);
        if (response?.replacementPreview) {
            this.replacementPreview = { ...response.replacementPreview, operation, body };
            return;
        }
        this.replacementPreview = undefined;
        if (response?.entries) {
            this.dirty = false;
            this.result = "Saved.";
            const entry = response.entries.find(e => e.definition.name === this.draft.name);
            if (entry) await this.open(entry);
            this.result = "Saved.";
        }
        else if (this.draft?.location === "Database") await this.refreshFailedDeployment();
    }

    confirmReplacement() {
        const preview = this.replacementPreview;
        if (preview) return preview.recovery
            ? this.finishRecovery(preview.operation, { ...preview.body, replacementToken: preview.token })
            : this.submit(preview.operation, { ...preview.body, replacementToken: preview.token });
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
                const entry = fresh.entries.find(e => e.definition.name === this.draft.name);
                if (entry?.observedTarget) {
                    this.selectedState = entry.state;
                    this.selectedError = entry.error;
                    this.observedTarget = entry.observedTarget;
                    this.draft = { ...current };
                    this.routeEnabled = !!current.route;
                    this.dirty = false;
                }
            }
        } catch { /* Preserve the original deployment error and revision. */ }
        finally { this.error = error; }
    }

    parsedTestArgs() {
        try {
            const parsed = JSON.parse(this.testArguments || "{}");
            return parsed && typeof parsed === "object" && !Array.isArray(parsed) ? parsed : null;
        } catch { return null; }
    }

    setTestArg(name, kind, rawValue) {
        const current = this.parsedTestArgs() ?? {};
        const next = { ...current };
        if (rawValue === "") delete next[name];
        else if (/^(int|int16|int32|int64|smallint|bigint|tinyint|decimal|numeric|number|float|double|single)/i.test(kind) && !Number.isNaN(Number(rawValue)))
            next[name] = Number(rawValue);
        else if (/^(bool|boolean|bit)$/i.test(kind) && (rawValue === "true" || rawValue === "false"))
            next[name] = rawValue === "true";
        else next[name] = rawValue;
        this.testArguments = JSON.stringify(next, null, 2);
    }

    async runTest() {
        if (this.dirty && !confirm("Test runs the saved procedure against the live site. Unsaved changes will be ignored. Continue?")) return;
        if (!this.testConfirmed && !confirm("Testing executes the saved procedure against the live site and may write data. Continue?")) return;
        this.testConfirmed = true;
        try {
            const args = JSON.parse(this.testArguments || "{}");
            const answer = await this.request("test", {
                name: this.draft.name, arguments: args, testAs: this.testAs || "Administrator",
                groups: this.testGroups ?? []
            });
            if (answer) this.testResult = answer;
        } catch (error) {
            this.error = error.message;
        }
    }

    async remove() {
        const requiresName = (this.usages?.length ?? 0) > 0;
        const confirmation = requiresName ? this.actionName : this.draft.name;
        if (requiresName && confirmation !== this.draft.name) return;
        const deletedName = this.draft.name;
        const response = await this.request("delete", {
            revision: this.editRevision ?? this.state.revision, name: deletedName, confirmation,
            expectedSourceSha256: this.sourceHash, removeOnly: ["Missing", "NotDeployed"].includes(this.selectedState)
        });
        if (response?.entries) {
            this.draft = undefined;
            this.baseline = undefined;
            this.selectedState = undefined;
            this.dirty = false;
            this.actionPanel = undefined;
            this.result = `Deleted ${deletedName}.`;
            this.notifySelection(undefined);
        }
    }

    async rename() {
        const newName = this.actionName;
        if (!this.validNewName(newName)) return;
        const oldName = this.draft.name;
        const updateReferences = this.updateReferences;
        const response = await this.request("rename", {
            revision: this.editRevision ?? this.state.revision, name: oldName, newName, updateReferences,
            expectedSourceSha256: this.sourceHash, usages: this.usages ?? []
        });
        if (response?.entries) {
            this.dirty = false;
            const entry = response.entries.find(e => e.definition.name === newName);
            if (entry) await this.open(entry);
            this.result = `Renamed ${oldName} to ${newName}.`;
        }
    }

    async loadUsages() {
        this.usages = await this.request("usages?name=" + encodeURIComponent(this.draft.name));
    }

    async recover(action, saved = false) {
        const source = !saved && this.draft.pendingSource ? "pending edit" : "last deployed source";
        if (!confirm(action === "overwrite" ? `Replace the database routine with the ${source}?` : "Import the current database definition and discard any pending edit?")) return;
        const body = {
            revision: this.editRevision ?? this.state.revision, name: this.draft.name,
            definition: action === "import" && this.observedTarget ? this.observedTarget : this.draft,
            expectedSourceSha256: this.sourceHash, code: saved ? this.draft.deployedSource : this.code, targets: this.targets([this.draft.name])
        };
        return this.finishRecovery(action, body);
    }

    async finishRecovery(action, body) {
        const response = await this.request(action, body);
        if (response?.replacementPreview) {
            this.replacementPreview = { ...response.replacementPreview, operation: action, body, recovery: true };
            return;
        }
        this.replacementPreview = undefined;
        const entry = response?.entries?.find(e => e.definition.name === this.draft.name);
        if (entry) {
            await this.open(entry);
            this.result = action === "overwrite" ? "Database routine overwritten." : "Imported current database definition.";
        }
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

    toggleTest() {
        this.testing = !this.testing;
        if (this.testing) this.actionPanel = undefined;
    }

    async previewAction(action) {
        if (this.actionPanel === action) {
            this.actionPanel = undefined;
            return;
        }
        if (action === "deploy-all") this.importing = false;
        this.testing = false;
        this.actionPanel = action;
        this.actionName = action === "rename" ? this.draft.name : "";
        this.updateReferences = true;
        this.usages = undefined;
        if (action !== "deploy-all") await this.loadUsages();
    }

    async loadImports() {
        this.actionPanel = undefined;
        this.importing = true;
        this.importConnection = this.state.connections.find(c => c.provider?.toLowerCase() !== "sqlite")?.name;
        this.imports = [];
        this.selectedImport = "";
        this.importFilter = "";
        this.importLoaded = false;
    }

    async findImports() {
        if (!this.importConnection) return;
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
            this.importing = false;
            const entry = response.entries.find(e => e.definition.name === definition.name);
            if (entry) await this.open(entry);
            this.result = `Imported ${definition.name}.`;
        }
    }

    importKey(entry) { return JSON.stringify([entry.schema ?? "", entry.name]); }
    validNewName(name) {
        return /^[A-Za-z][A-Za-z0-9_]*$/.test(name ?? "") && name.length <= (this.nameLimit ?? 63) && !keywords.has(name)
            && !this.state.entries.some(e => e.definition.name.toLowerCase() === name.toLowerCase());
    }

    field(label, key, type = "text", placeholder = "") {
        return html`<label>${label}
            <input type=${type} placeholder=${placeholder}
                ?disabled=${this.registering && key === "name" || !!this.selectedState && (key === "name" || key === "schema" && this.baseline?.location === "Database")}
                .value=${String(this.draft[key] ?? "")}
                @input=${event => this.change(key, type === "number" ? Number(event.target.value) : event.target.value)}>
        </label>`;
    }

    select(label, key, choices) {
        return html`<label>${label}
            <select ?disabled=${this.registering && key === "location" || key === "connection" && this.baseline?.location === "Database"} @change=${event => this.change(key, event.target.value || null)}>
                ${choices.map(([value, title]) => html`<option value=${value}
                    ?selected=${(this.draft[key] ?? "") === value}>${title}</option>`)}
            </select>
        </label>`;
    }

    groups(selected, onChange) {
        if (!this.state.groups?.length) return html`<p class="hint">No Umbraco Member groups exist on this site yet.</p>`;
        return html`<div class="groups-grid" role="group" aria-label="Member groups">${this.state.groups.map(group => html`<label class="choice">
            <input type="checkbox" .checked=${selected.includes(group)} @change=${event =>
                onChange(event.target.checked ? [...selected, group] : selected.filter(g => g !== group))}>
            ${group}</label>`)}</div>`;
    }

    renderImport() {
        const query = (this.importFilter ?? "").trim().toLowerCase();
        const filtered = (this.imports ?? []).filter(e => !query || [e.schema, e.name].filter(Boolean).join(".").toLowerCase().includes(query));
        const chosen = this.imports?.find(e => this.importKey(e) === this.selectedImport);
        return html`<section class="panel" aria-label="Import from database">
            <div class="panel-header"><h2>Import from database</h2></div>
            <p class="hint">Imports an existing routine without exposing a public HTTP route until you configure one.</p>
            <div class="grid-2">
                <label>Connection <select @change=${event => {
                    this.importConnection = event.target.value;
                    this.imports = [];
                    this.selectedImport = "";
                    this.importLoaded = false;
                }}>
                    ${this.state.connections.filter(c => c.provider?.toLowerCase() !== "sqlite").map(c =>
                        html`<option value=${c.name} ?selected=${c.name === this.importConnection}>${c.label}</option>`)}
                </select></label>
            </div>
            <div class="actions">
                <button ?disabled=${this.busy || !this.importConnection} @click=${this.findImports}>Find routines</button>
            </div>
            ${this.importLoaded && !this.imports?.length ? html`<p>No unregistered routines were found on this connection.</p>` : ""}
            ${this.imports?.length ? html`
                ${this.imports.length > 6 ? html`<label>Filter routines <input type="search" placeholder="Search by schema or name…"
                    .value=${this.importFilter ?? ""} @input=${event => this.importFilter = event.target.value}></label>` : ""}
                <label>Routine <select @change=${event => this.selectedImport = event.target.value}>
                    <option value="">Choose a routine (${filtered.length})</option>
                    ${filtered.map(e => html`<option value=${this.importKey(e)} ?selected=${this.selectedImport === this.importKey(e)}>${[e.schema, e.name].filter(Boolean).join(".")}${e.objectKind ? ` (${e.objectKind})` : ""}</option>`)}
                </select></label>
                ${chosen ? html`<p class="hint">Target: <code>${[this.importConnection, chosen.schema, chosen.objectName ?? chosen.name].filter(Boolean).join(".")}</code>${chosen.parameters?.length ? ` · ${chosen.parameters.length} parameter(s)` : ""}</p>` : ""}
            ` : ""}
            <div class="actions">
                <button class="primary" ?disabled=${this.busy || !this.selectedImport} @click=${this.importRoutine}>Import</button>
                <button @click=${() => this.importing = false}>Cancel</button>
            </div>
        </section>`;
    }

    renderTest() {
        const inputs = (this.baseline?.parameters ?? []).filter(p => p.source !== "Context" && p.direction !== "Out"
            && p.name.replaceAll("_", "").toLowerCase() !== "abbody");
        const parsedArgs = this.parsedTestArgs();
        const answer = this.testResult;
        const statusTone = !answer ? "" : answer.status >= 200 && answer.status < 300 ? "ok" : answer.status < 500 ? "warn" : "failed";
        const previewPayload = answer ? (answer.body !== undefined ? answer.body : answer) : undefined;
        return html`<section class="panel" aria-label="Test saved procedure">
            <div class="panel-header"><h2>Test saved procedure</h2></div>
            <p class="hint">Executes the saved implementation against live data and can write even when the HTTP method is GET.</p>
            <label>Run as <select @change=${event => this.testAs = event.target.value}>
                ${[["Administrator", "Current administrator"], ["Anonymous", "Anonymous"], ["MemberGroups", "Member with selected groups"]].map(([value, label]) => html`<option value=${value}
                    ?selected=${(this.testAs ?? "Administrator") === value}>${label}</option>`)}
            </select></label>
            ${this.testAs === "MemberGroups" ? this.groups(this.testGroups ?? [], value => this.testGroups = value) : ""}
            ${inputs.length && parsedArgs ? html`<div class="param-inputs">${inputs.map(p => html`<label>
                <span>${p.name} <span class="badge">${p.source} · ${p.kind}${p.required ? " *" : ""}</span></span>
                <input type="text" placeholder=${p.hasDefault ? "Default" : p.kind}
                    .value=${parsedArgs[p.name] === undefined || parsedArgs[p.name] === null ? "" : typeof parsedArgs[p.name] === "object" ? JSON.stringify(parsedArgs[p.name]) : String(parsedArgs[p.name])}
                    @input=${event => this.setTestArg(p.name, p.kind, event.target.value)}>
            </label>`)}</div>` : ""}
            <label>Arguments as JSON <textarea rows="4" .value=${this.testArguments ?? "{}"}
                @input=${event => this.testArguments = event.target.value}></textarea></label>
            <div class="actions">
                <button class="primary" ?disabled=${this.busy} @click=${this.runTest}>Run live test</button>
                <button @click=${() => this.testing = false}>Close</button>
            </div>
            ${answer ? html`<div class="test-output" role="status">
                <div class="actions">
                    <span class="badge ${statusTone}">HTTP ${answer.status}</span>
                    ${answer.error ? html`<span>${answer.error}</span>` : answer.status === 204 ? html`<span>No content returned.</span>` : ""}
                </div>
                ${previewPayload !== null && previewPayload !== undefined ? html`<pre class="code-output">${JSON.stringify(previewPayload, null, 2)}</pre>` : ""}
            </div>` : ""}
        </section>`;
    }

    renderUsages() {
        if (this.usages === undefined) return this.error
            ? html`<p>Could not load usages.</p><button @click=${this.loadUsages}>Retry</button>`
            : html`<p>Loading usages…</p>`;
        if (!this.usages?.length) return html`<p>No referencing content was found.</p>`;
        return html`<ul class="usage-list">${this.usages.map(usage => html`<li class="usage-item">
            ${usage.key && usage.key !== "00000000-0000-0000-0000-000000000000"
                ? html`<a href=${`${backofficePath}/section/content/workspace/document/edit/${usage.key}`} target="_blank" rel="noopener">${usage.name}</a>`
                : html`<strong>${usage.name}</strong>`}
            <span class="badge">${usage.operation}</span>
            <span class="badge">${usage.direct ? "Direct" : "Indirect"}</span>
            ${usage.trashed ? html`<span class="badge warn">Recycle bin</span>` : ""}
        </li>`)}</ul>`;
    }

    renderAction() {
        if (!this.actionPanel) return "";
        if (this.actionPanel === "deploy-all") {
            const candidates = this.state.entries.filter(e => e.definition.location === "Database"
                && ["Drifted", "Missing"].includes(e.state) && !e.definition.pendingSource);
            return html`<section class="panel">
                <div class="panel-header"><h2>Deploy saved database procedures</h2></div>
                <p>These objects will be replaced or recreated from their saved source.</p>
                ${candidates.length ? html`<ul class="usage-list">${candidates.map(e => html`<li class="usage-item"><strong>${e.definition.name}</strong><span class="badge ${stateTone(e.state)}">${e.state}</span><code>${[e.definition.connection, e.definition.schema, e.definition.objectName ?? e.definition.name].filter(Boolean).join(".")}</code></li>`)}</ul>`
                    : html`<p>No procedures need deployment.</p>`}
                <div class="actions">
                    <button class="primary" ?disabled=${this.busy || !candidates.length} @click=${this.deployAll}>Deploy listed procedures</button>
                    <button @click=${() => this.actionPanel = undefined}>Cancel</button>
                </div>
            </section>`;
        }
        const rename = this.actionPanel === "rename", remove = this.actionPanel === "delete";
        const referenced = (this.usages?.length ?? 0) > 0;
        const removeOnly = ["Missing", "NotDeployed"].includes(this.selectedState);
        return html`<section class="panel">
            <div class="panel-header"><h2>${rename ? "Rename procedure" : remove ? "Delete procedure" : "Used by"}</h2></div>
            ${this.renderUsages()}
            ${rename ? html`<label>New name <input .value=${this.actionName ?? ""} @input=${e => this.actionName = e.target.value}></label>
                <label class="choice"><input type="checkbox" .checked=${this.updateReferences} @change=${e => this.updateReferences = e.target.checked}>Update referencing content</label>
                <p class="hint">The old implementation is removed after the replacement is ready. Check any cleanup warning if the operation stops.</p>
                <div class="actions">
                    <button class="primary" ?disabled=${this.busy || !this.usages || !this.validNewName(this.actionName)} @click=${this.rename}>Confirm rename</button>
                    <button @click=${() => this.actionPanel = undefined}>Close</button>
                </div>` : ""}
            ${remove ? html`
                ${referenced ? html`<p>References will become unavailable. Type <strong>${this.draft.name}</strong> to confirm deletion.</p>
                    <label>Confirm name <input .value=${this.actionName ?? ""} @input=${e => this.actionName = e.target.value}></label>`
                    : html`<p>${removeOnly ? "Removes this registration from procedures.json." : `Removes ${this.draft.name} and its ${this.draft.location === "Database" ? "database routine" : "C# file"}.`}</p>`}
                <div class="actions">
                    <button class="danger" ?disabled=${this.busy || !this.usages || referenced && this.actionName !== this.draft.name} @click=${this.remove}>Confirm delete</button>
                    <button @click=${() => this.actionPanel = undefined}>Close</button>
                </div>` : ""}
            ${!rename && !remove ? html`<div class="actions"><button @click=${() => this.actionPanel = undefined}>Close</button></div>` : ""}
        </section>`;
    }

    renderParameters() {
        const parameters = this.baseline?.parameters ?? [];
        const columns = this.baseline?.columns ?? [];
        return html`<section class="step-section"><h2>Saved parameters</h2>
            ${parameters.length ? html`<table><thead><tr><th>Name</th><th>Source</th><th>Kind</th><th>Direction</th><th>Required</th><th>Default</th></tr></thead>
                <tbody>${parameters.map(p => html`<tr><td><code>${p.name}</code></td><td><span class="badge">${p.source}</span></td><td><code>${p.kind}</code></td>
                    <td>${p.direction}</td><td>${p.required ? "Yes" : "No"}</td><td>${p.hasDefault ? "Yes" : "No"}</td></tr>`)}</tbody></table>`
                : html`<p>No saved parameters.</p>`}
            ${columns.length ? html`<h3>Discovered result columns</h3>
                <table><thead><tr><th>Column</th><th>Kind</th></tr></thead>
                <tbody>${columns.map(c => html`<tr><td><code>${c.name}</code></td><td><code>${c.kind}</code></td></tr>`)}</tbody></table>` : ""}
        </section>`;
    }

    renderDirectory(editable, hasDatabase) {
        const entries = this.state.entries ?? [];
        if (!entries.length) {
            return html`<div class="empty-state">
                <h3>No procedures registered yet</h3>
                <p>Create a C# or database procedure to expose a GET or POST endpoint under <code>${pathBase}${this.state.basePath ?? "/api/data"}</code>, or call it from a SQL data source with <code>PROCEDURE Name</code>.</p>
                ${!this.state.canCompile && !hasDatabase ? html`<p class="error-text">Enable C# compilation or configure a SQL Server, PostgreSQL or Oracle connection first.</p>` : ""}
            </div>`;
        }
        const query = (this.directoryFilter ?? "").trim().toLowerCase();
        const filtered = query ? entries.filter(entry => {
            const d = entry.definition;
            const target = d.location === "CSharp" ? d.codePath : [d.connection, d.schema, d.objectName ?? d.name].filter(Boolean).join(".");
            return `${d.name} ${d.route ?? ""} ${target ?? ""} ${entry.state ?? ""}`.toLowerCase().includes(query);
        }) : entries;
        return html`
            ${entries.length > 4 || query.length > 0 ? html`<div class="directory-toolbar">
                <input class="directory-filter" type="search" aria-label="Filter procedures" placeholder="Filter procedures…"
                    .value=${this.directoryFilter ?? ""} @input=${event => this.directoryFilter = event.target.value}>
            </div>` : ""}
            ${filtered.length ? html`<table aria-label="Registered procedures">
                <thead><tr><th>Name</th><th>Location</th><th>HTTP route</th><th>Callers</th><th>State</th></tr></thead>
                <tbody>${filtered.map(entry => {
                    const d = entry.definition;
                    const target = d.location === "CSharp" ? d.codePath : [d.connection, d.schema, d.objectName ?? d.name].filter(Boolean).join(".");
                    return html`<tr>
                        <td><button class="link" @click=${() => this.open(entry)}>${d.name}</button></td>
                        <td>${d.location === "CSharp" ? "C#" : "Database"} · <code>${target}</code></td>
                        <td>${d.route ? html`<span class="badge method">${d.method}</span> <code>${pathBase}${this.state.basePath ?? "/api/data"}/${d.route}</code>` : html`<span class="hint">Data source only</span>`}</td>
                        <td>${d.callers === "MemberGroups" ? `Groups (${d.memberGroups?.join(", ")})` : d.callers === "SignedIn" ? "Signed in" : d.callers === "Anonymous" ? "Anonymous" : "Data source"}</td>
                        <td><span class="badge ${stateTone(entry.state)}">${entry.state}</span></td>
                    </tr>`;
                })}</tbody>
            </table>` : html`<p>No procedures match your search.</p>`}
        `;
    }

    render() {
        const draft = this.draft;
        if (!this.state) return html`<p role="status">${this.error || "Loading procedures…"}</p>`;
        const editable = !this.state.readOnly && !this.busy;
        const hasDatabase = this.state.connections.some(c => c.provider?.toLowerCase() !== "sqlite");
        const deployCandidates = (this.state.entries ?? []).filter(e => e.definition.location === "Database"
            && ["Drifted", "Missing"].includes(e.state) && !e.definition.pendingSource).length;
        return html`
            ${!draft ? html`<div class="header-bar">
                <div>
                    <h2>Procedures</h2>
                    <p>Database routines and C# classes exposed as HTTP endpoints or SQL data source operations.</p>
                </div>
                <div class="actions">
                    <button class="primary" ?disabled=${!editable || !this.state.canCompile && !hasDatabase} @click=${this.create}>New procedure</button>
                    <button ?disabled=${!editable || !hasDatabase} @click=${this.loadImports}>Import from database</button>
                    <button ?disabled=${!editable} @click=${() => this.previewAction("deploy-all")}>Deploy all${deployCandidates ? ` (${deployCandidates})` : ""}</button>
                    <button ?disabled=${!editable} @click=${async () => {
                        if (await this.request("rebuild", { revision: this.state.revision })) this.result = "Rebuilt procedure usage index.";
                    }}>Rebuild usages</button>
                    <button ?disabled=${this.busy} @click=${() => this.request("")}>Refresh</button>
                </div>
            </div>` : ""}
            ${this.state.readOnly ? html`<div class="banner warn" role="note"><strong>Read-only.</strong> ${this.state.reason || "Editing is disabled by AppBlocks:Code:ReadOnly."}</div>` : ""}
            ${this.error ? html`<div class="banner error" role="alert">${this.error}</div>` : ""}
            ${this.result ? html`<div class="banner notice" role="status">${this.result}</div>` : ""}
            ${!this.state.readOnly && this.state.reason && !this.state.canCompile ? html`<div class="banner warn">${this.state.reason}</div>` : ""}
            ${this.state.problems?.length ? html`<ul class="banner error" role="alert">${this.state.problems.map(problem => html`<li>${problem}</li>`)}</ul>` : ""}
            ${!draft && this.importing ? this.renderImport() : ""}
            ${!draft && this.actionPanel === "deploy-all" ? this.renderAction() : ""}
            ${draft ? html`
                <div class="draft-header">
                    <div class="draft-title">
                        <button class="subtle" @click=${this.closeDraft}>All procedures</button>
                        <span>${this.registering ? `Registering ${this.registerPath}` : this.selectedState ? this.baseline?.name : "New procedure"}</span>
                        ${this.selectedState ? html`<span class="badge ${stateTone(this.selectedState)}">${this.selectedState}</span>` : html`<span class="badge">Draft</span>`}
                        ${this.dirty ? html`<span class="badge warn">Unsaved changes</span>` : ""}
                    </div>
                </div>
                ${this.selectedError ? html`<div class="banner error" role="alert">${this.selectedError}</div>` : ""}
                ${draft.pendingSource ? html`<div class="banner warn">A previous deployment failed. The editor shows the pending source. Save to retry.</div>` : ""}

                <section class="step-section">
                    <div class="step-header"><h2>1. Name</h2><span class="hint">Up to ${this.nameLimit ?? 63} characters</span></div>
                    ${this.field("Procedure name", "name", "text", "OrderSummary")}
                    ${this.nameProblem ? html`<p class="error-text" role="status">${this.nameProblem}</p>` : ""}
                </section>

                <section class="step-section">
                    <div class="step-header"><h2>2. API</h2><span class="hint">${this.routeEnabled ? "HTTP endpoint & SQL data sources" : "SQL data sources only"}</span></div>
                    <label class="choice"><input type="checkbox" .checked=${this.routeEnabled ?? false}
                        @change=${event => {
                            this.routeEnabled = event.target.checked;
                            if (!this.routeEnabled) this.change("route", "");
                            else this.change("callers", this.draft.callers ?? "SignedIn");
                        }}>Expose an HTTP route</label>
                    ${this.routeEnabled ? html`
                        <div class="grid-2">
                            ${this.field("Route", "route", "text", "orders/:id")}
                            ${draft.route ? this.select("Method", "method", [["GET", "GET"], ["POST", "POST"]]) : ""}
                        </div>
                        ${draft.route ? html`<div class="route-preview"><span class="badge method">${draft.method ?? "GET"}</span><code>${this.routePreview}</code></div>` : ""}
                        ${draft.method === "POST" && draft.callers === "Anonymous" ? html`<label class="choice">
                            <input type="checkbox" .checked=${draft.allowAnonymousPost}
                                @change=${event => this.change("allowAnonymousPost", event.target.checked)}>Allow anonymous POST</label>` : ""}
                    ` : ""}
                    ${this.select("Callers", "callers", [
                        ...(!this.routeEnabled ? [["", "Defer to data source"]] : []),
                        ["SignedIn", "Signed in"], ["Anonymous", "Anonymous"], ["MemberGroups", "Member groups"]
                    ])}
                    ${draft.callers === "MemberGroups" ? this.groups(draft.memberGroups ?? [], value => this.change("memberGroups", value)) : ""}
                    <div class="grid-2">
                        ${this.select("Response", "response", ["Auto", "Collection", "Single", "None"].map(x => [x, x]))}
                        ${this.field("Maximum rows", "maxRows", "number")}
                    </div>
                    <p class="hint">${responseHints[draft.response] ?? ""}</p>
                    ${this.settingProblem ? html`<p class="error-text" role="status">${this.settingProblem}</p>` : ""}
                </section>

                <section class="step-section">
                    <div class="step-header"><h2>3. Location</h2></div>
                    <div class="grid-2">
                        ${this.select("Location", "location", [
                            ...(this.state.canCompile || draft.location === "CSharp" ? [["CSharp", "C#"]] : []),
                            ...(hasDatabase ? [["Database", "Database"]] : [])
                        ])}
                        ${draft.location === "Database" ? this.select("Connection", "connection", this.state.connections
                            .filter(c => c.provider?.toLowerCase() !== "sqlite").map(c => [c.name, c.label])) : ""}
                    </div>
                    ${draft.location === "Database" ? this.field("Schema (optional)", "schema", "text", "Default connection schema") : ""}
                    <div class="target-bar"><span>Target</span><code>${this.target}</code></div>
                    ${this.baseline && this.baseline.location !== draft.location ? html`<p class="error-text">Changing location leaves <code>${this.previousTarget}</code> in place. Remove it after verifying the new target.</p>` : ""}
                </section>

                <section class="step-section">
                    <div class="code-toolbar">
                        <h2>4. Code</h2>
                        <div class="actions" style="margin:0">
                            ${draft.location === "Database" && !this.connection?.provider?.toLowerCase().startsWith("oracle") ? html`
                                <label>Starter type <select @change=${event => {
                                    this.sqlKind = event.target.value;
                                    if (!this.selectedState && this.code === this.generated) this.code = this.generated = this.template();
                                }}>
                                    ${["function", "procedure"].map(kind => html`<option value=${kind} ?selected=${this.sqlKind === kind}>${kind === "function" ? "Table-valued function" : "Procedure"}</option>`)}
                                </select></label>` : ""}
                            <button ?disabled=${!editable || this.registering} @click=${this.regenerate}>Generate starter</button>
                        </div>
                    </div>
                    <umb-code-editor language=${draft.location === "CSharp" ? "csharp" : "sql"}
                        label=${`${draft.location === "CSharp" ? "C#" : "SQL"} source of ${draft.name || "procedure"}`}
                        .code=${this.code ?? ""} ?readonly=${!editable || draft.location === "CSharp" && !this.state.canCompile}
                        @input=${event => { this.code = event.target.code; this.dirty = true; this.replacementPreview = undefined; }}
                        @keydown=${event => { if ((event.ctrlKey || event.metaKey) && event.key === "s") { event.preventDefault(); void this.save(); } }}></umb-code-editor>
                    <div class="actions">
                        <button class="primary" ?disabled=${!this.canSave} @click=${this.save}>Save</button>
                        ${this.selectedState ? html`
                            <button ?disabled=${!editable || this.dirty} @click=${this.toggleTest}>Test live</button>
                            <button ?disabled=${!editable || this.dirty || draft.location === "Database" && (this.selectedState !== "Ready" || !!draft.pendingSource)} @click=${() => this.previewAction("rename")}>Rename</button>
                            <button ?disabled=${!editable || this.dirty} @click=${() => this.previewAction("delete")}>Delete</button>
                            <button ?disabled=${this.dirty} @click=${() => this.previewAction("usages")}>Used by</button>
                        ` : html`<button @click=${this.closeDraft}>Cancel</button>`}
                        ${["Drifted", "Invalid", "Missing", "NotDeployed"].includes(this.selectedState) && draft.location === "Database" ? html`
                            <button ?disabled=${!editable || this.dirty} @click=${() => this.recover("overwrite")}>${draft.pendingSource ? "Overwrite with pending source" : "Overwrite database"}</button>
                            ${draft.pendingSource && draft.deployedSource ? html`<button ?disabled=${!editable || this.dirty} @click=${() => this.recover("overwrite", true)}>Overwrite with last deployed source</button>` : ""}
                            ${this.observedTarget || !["Missing", "NotDeployed"].includes(this.selectedState) ? html`<button ?disabled=${!editable || this.dirty} @click=${() => this.recover("import")}>Import current definition</button>` : ""}
                        ` : ""}
                    </div>
                    ${draft.location === "Database" && this.selectedState && (this.selectedState !== "Ready" || draft.pendingSource) ? html`<p class="hint">Rename requires a ready database routine with no pending source. Reconcile the current definition first.</p>` : ""}
                    ${this.observedTarget ? html`<p class="banner warn">An existing routine was found at <code>${[this.observedTarget.connection, this.observedTarget.schema, this.observedTarget.objectName].filter(Boolean).join(".")}</code> (${this.observedTarget.objectKind}). Import its definition or explicitly overwrite it.</p>` : ""}
                    ${this.replacementPreview ? html`<section class="panel" aria-label="Confirm routine recreation">
                        <h2>Confirm PostgreSQL routine recreation</h2>
                        <p>The existing routine must be recreated to apply this change.</p>
                        <p>Current identity <code>${this.replacementPreview.currentIdentity}</code></p>
                        <p>Proposed identity <code>${this.replacementPreview.proposedIdentity}</code></p>
                        <div class="actions"><button class="danger" ?disabled=${this.busy} @click=${this.confirmReplacement}>Confirm recreation</button>
                        <button @click=${() => this.replacementPreview = undefined}>Cancel</button></div>
                    </section>` : ""}
                    ${this.testing ? this.renderTest() : ""}
                    ${this.actionPanel && this.actionPanel !== "deploy-all" ? this.renderAction() : ""}
                </section>
                ${this.selectedState ? this.renderParameters() : ""}
            ` : this.renderDirectory(editable, hasDatabase)}
        `;
    }
}

customElements.define("appblocks-procedures", ProceduresWorkspace);
