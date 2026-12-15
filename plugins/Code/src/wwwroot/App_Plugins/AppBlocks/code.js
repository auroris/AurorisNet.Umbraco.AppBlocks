import { UmbLitElement } from "@umbraco-cms/backoffice/lit-element";
import { html, css } from "@umbraco-cms/backoffice/external/lit";
import { UMB_AUTH_CONTEXT } from "@umbraco-cms/backoffice/auth";
import "@umbraco-cms/backoffice/components";
// Defines umb-code-editor, the backoffice's Monaco, which the backoffice otherwise loads only for its own editors.
import "@umbraco-cms/backoffice/code-editor";
import { appBlocksRequest, backofficePath } from "./api.js";
import "./procedures.js";
import { forgetCatalogue } from "../ApplicationBlocks/catalogue.repository.js";

// A blank file's class name from its file name: the name's words joined, each starting with a capital, so "Order Form.cs"
// declares OrderForm, with an underscore in front when it would start with a digit.
function className(fileName) {
    const words = fileName.replace(/\.cs$/, "").split(/[^\p{L}\p{Nd}_]+/u).filter(Boolean);
    const name = words.map(word => word[0].toUpperCase() + word.slice(1)).join("");
    return !name ? "NewClass" : /^[\p{L}_]/u.test(name) ? name : `_${name}`;
}
// What the server accepts as a new file's path: folders and a file ending in .cs, each name without control characters
// or \ / : * ? " < > |, not starting with a dot or a space, not ending with a dot or a space, and not a device name such as
// CON or LPT1. The browser compiles a pattern with the v flag, which wants / and | escaped inside a class.
const pathCharacter = String.raw`[^\x00-\x1f\\\/:*?"<>\|]`, lastCharacter = String.raw`[^\x00-\x1f\\\/:*?"<>\|. ]`;
const deviceName = String.raw`(?:[Cc][Oo][Nn]|[Pp][Rr][Nn]|[Aa][Uu][Xx]|[Nn][Uu][Ll]|[Cc][Oo][Mm][1-9]|[Ll][Pp][Tt][1-9])`;
const newFilePattern = String.raw`(?:(?![. ])(?!${deviceName}(?:\.[^\/]*)?\/)${pathCharacter}*${lastCharacter}\/)*(?![. ])(?!${deviceName}\.)${pathCharacter}*\.cs`;
const accessChoices = [["public", "Public", "Anyone the page admits may read, with or without an account."],
    ["notPublic", "Not public", "Any signed-in Member or backoffice User may read."],
    ["specificGroups", "Specific groups", "Only Members and Users in the read or write groups below may read."]];

// Carries file, line, or registration handoffs across Umbraco router tab transitions.
let pendingHandoff = null;

/** Procedures & C# workspace views: Procedures, C# classes, Class wizard, and Compilation. */
export default class CodeWorkspace extends UmbLitElement {
    static properties = {
        tab: { state: true }, ready: { state: true },
        procedureEntries: { state: true }, initialName: { state: true }, registerPath: { state: true },
        state: { state: true }, loading: { state: true }, busy: { state: true }, error: { state: true }, message: { state: true },
        subview: { state: true }, open: { state: true }, draft: { state: true }, folder: { state: true }, newPath: { state: true },
        wizard: { state: true }, treeFilter: { state: true },
        folderPrompt: { state: true }, folderDraft: { state: true }, renameTarget: { state: true }, renameDraft: { state: true },
    };
    static styles = css`
        :host { display:block; height:100%; min-height:0; color:var(--uui-color-text); }
        * { box-sizing:border-box; }
        uui-box { display:block; }
        h2 { margin:0 0 6px; font-size:18px; }
        h3 { margin:18px 0 8px; font-size:15px; color:var(--uui-color-text); }
        .section-label { margin:12px 0 6px; font-size:12px; font-weight:700; text-transform:uppercase; letter-spacing:.04em; color:var(--uui-color-text-alt); }
        p { line-height:1.6; color:var(--uui-color-text-alt); margin:4px 0 12px; }
        a { color:var(--uui-color-interactive); }
        .top-bar { display:flex; flex-wrap:wrap; align-items:center; justify-content:space-between; gap:8px 16px; margin-bottom:14px; }
        .top-bar p { margin:0; font-size:13px; flex:1; min-width:280px; }
        .compile-pill { display:inline-flex; align-items:center; gap:8px; font-size:13px; white-space:nowrap; }
        .error, .notice, .readonly { padding:12px 16px; border-left:3px solid; border-radius:var(--uui-border-radius); background:var(--uui-color-surface); margin-bottom:16px; line-height:1.5; }
        .error { color:var(--uui-color-danger); border-left-color:var(--uui-color-danger); }
        .notice { color:var(--uui-color-positive); border-left-color:var(--uui-color-positive); }
        .readonly { border-left-color:var(--uui-color-warning); }
        button { border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); padding:8px 14px; background:var(--uui-color-surface); color:inherit; cursor:pointer; font:inherit; transition:border-color .12s, background .12s; }
        button:hover:not(:disabled):not([aria-current=true]) { border-color:var(--uui-color-interactive); background:var(--uui-color-surface-emphasis, var(--uui-color-surface-alt)); }
        button.primary { background:var(--uui-color-interactive); border-color:var(--uui-color-interactive); color:var(--uui-color-interactive-contrast); font-weight:600; }
        button.primary:hover:not(:disabled) { background:var(--uui-color-interactive-emphasis, var(--uui-color-interactive)); }
        button.subtle { padding:4px 10px; font-size:12px; }
        button:disabled { opacity:.55; cursor:default; }
        :focus-visible { outline:2px solid var(--uui-color-focus); outline-offset:2px; }
        input[type=text], input[type=search], select { width:100%; max-width:540px; border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); background:var(--uui-color-surface); color:inherit; padding:8px 10px; font:inherit; }
        label { display:block; font-weight:600; margin:12px 0 6px; font-size:13px; }
        .choice { font-weight:normal; display:flex; gap:8px; align-items:flex-start; margin:6px 0; cursor:pointer; }
        .choice small { display:block; color:var(--uui-color-text-alt); margin-top:2px; }
        fieldset { border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); padding:10px 14px; margin:10px 0; background:var(--uui-color-surface); }
        legend { font-weight:600; padding:0 6px; }
        .classes-layout { display:grid; grid-template-columns:minmax(240px, 290px) minmax(0, 1fr); gap:20px; align-items:start; }
        @media (max-width: 860px) { .classes-layout { grid-template-columns:1fr; } }
        .tree-filter { margin:8px 0 6px; max-width:none; padding:6px 9px; font-size:13px; }
        .tree ul { list-style:none; margin:6px 0 0; padding:0; display:grid; gap:2px; }
        .tree li button { display:flex; gap:7px; align-items:center; width:100%; text-align:left; border:0; border-radius:var(--uui-border-radius); padding:6px 8px; background:none; }
        .tree li button:hover:not([aria-current=true]) { background:var(--uui-color-surface-alt); }
        .tree li button[aria-current=true] { background:var(--uui-color-interactive); color:var(--uui-color-interactive-contrast); font-weight:600; }
        .tree li button.folder { font-weight:600; }
        .tree li button.selected-folder { outline:1px dashed var(--uui-color-border-emphasis); background:var(--uui-color-surface-alt); }
        .tree .item-name { flex:1; min-width:0; overflow:hidden; text-overflow:ellipsis; white-space:nowrap; }
        .folder-note { font-size:12px; margin:8px 0; padding:6px 8px; background:var(--uui-color-surface-alt); border-radius:var(--uui-border-radius); overflow-wrap:anywhere; }
        .inline-form { background:var(--uui-color-surface-alt); border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); padding:10px 12px; margin:8px 0 12px; }
        .inline-form label { margin-top:0; font-size:12px; }
        .inline-form input { max-width:none; margin-bottom:8px; }
        .file-toolbar { display:flex; flex-wrap:wrap; gap:8px; align-items:center; padding-bottom:12px; margin-bottom:12px; border-bottom:1px solid var(--uui-color-border); }
        .file-toolbar .path { flex:1; min-width:180px; font-family:ui-monospace,monospace; font-size:13px; font-weight:600; overflow-wrap:anywhere; display:flex; align-items:center; gap:8px; }
        .file-diagnostics { list-style:none; padding:8px 12px; margin:0 0 12px; border-radius:var(--uui-border-radius); background:var(--uui-color-surface-alt); border:1px solid var(--uui-color-border); font-size:12px; display:grid; gap:4px; }
        .file-diagnostics button { border:0; background:none; padding:0; color:var(--uui-color-interactive); text-decoration:underline; font-family:ui-monospace,monospace; font-size:12px; }
        .actions { display:flex; flex-wrap:wrap; gap:8px; align-items:center; margin:10px 0; }
        umb-code-editor { display:block; height:60vh; min-height:340px; border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); overflow:hidden; }
        umb-code-editor.preview { height:42vh; min-height:260px; }
        .badge { display:inline-flex; align-items:center; font-size:11px; font-weight:600; line-height:1.2; border-radius:999px; padding:3px 9px; background:var(--uui-color-surface-alt); color:var(--uui-color-text); white-space:nowrap; }
        .badge.ok { background:var(--uui-color-positive); color:var(--uui-color-positive-contrast); }
        .badge.warn { background:var(--uui-color-warning); color:var(--uui-color-warning-contrast); }
        .badge.failed { background:var(--uui-color-danger); color:var(--uui-color-danger-contrast); }
        .toolbar { display:flex; flex-wrap:wrap; align-items:flex-start; justify-content:space-between; gap:12px; padding-bottom:14px; margin-bottom:16px; border-bottom:1px solid var(--uui-color-border); }
        .toolbar p { margin:4px 0 0; }
        .toolbar .actions { margin:0; }
        .wizard-step { border:1px solid var(--uui-color-border); border-radius:var(--uui-border-radius); padding:16px 18px; margin:14px 0; background:var(--uui-color-surface); }
        .wizard-step h3 { margin-top:0; }
        .wizard-grid { display:grid; grid-template-columns:repeat(auto-fit, minmax(220px, 1fr)); gap:8px 16px; max-width:760px; }
        .wizard-grid input, .wizard-grid select { max-width:none; }
        .compile-facts { display:grid; grid-template-columns:max-content 1fr; gap:6px 16px; margin:0 0 18px; font-size:13px; }
        .compile-facts dt { font-weight:600; color:var(--uui-color-text-alt); }
        .compile-facts dd { margin:0; }
        table { width:100%; border-collapse:collapse; font-size:13px; }
        th { text-align:left; font-size:12px; color:var(--uui-color-text-alt); font-weight:600; }
        th, td { padding:10px; border-bottom:1px solid var(--uui-color-border); vertical-align:top; }
        td.where button, td.type-link button { border:0; background:none; padding:0; color:var(--uui-color-interactive); text-decoration:underline; font-family:ui-monospace,monospace; font-size:12px; }
        tr.error-row td:first-child { color:var(--uui-color-danger); font-weight:600; }
        .groups { display:grid; grid-template-columns:repeat(auto-fill, minmax(180px, 1fr)); gap:4px 12px; }
        .empty-editor { padding:28px 12px; max-width:600px; }
    `;
    constructor() {
        super();
        this.tab = "procedures";
        this.ready = false;
        this.loading = true;
        this.subview = "empty";
        this.folder = "";
        this.treeFilter = "";
        this.consumeContext(UMB_AUTH_CONTEXT, auth => {
            if (auth) {
                this.auth = auth;
                this.ready = true;
                void this.activateTab();
            }
        });
    }
    set manifest(value) {
        const nextTab = value?.meta?.pathname || "procedures";
        const changed = this.tab !== nextTab;
        this.tab = nextTab;
        if (this.auth && (changed || !this.activated)) void this.activateTab();
    }
    viewUrl(tab) {
        return `${backofficePath}/section/settings/workspace/appblocks-code/view/${tab}`;
    }
    get dirty() { return !!(this.open && this.draft !== this.open.content); }
    canLeave() {
        if (this.tab === "procedures") return this.renderRoot.querySelector("appblocks-procedures")?.canLeave() ?? true;
        if (this.tab === "classes") return !this.dirty || confirm(`Discard the unsaved changes to ${this.open.path}?`);
        return true;
    }
    navigateToTab(tab, handoff = null) {
        if (!this.canLeave()) return;
        pendingHandoff = handoff ? { tab, ...handoff } : null;
        const link = document.createElement("a");
        link.href = this.viewUrl(tab);
        link.hidden = true;
        this.renderRoot.append(link);
        const event = new MouseEvent("click", { bubbles: true, cancelable: true, composed: true });
        link.dispatchEvent(event);
        link.remove();
        if (!event.defaultPrevented) {
            this.tab = tab;
            void this.activateTab();
        }
    }
    async activateTab() {
        this.activated = true;
        const handoff = pendingHandoff?.tab === this.tab ? pendingHandoff : null;
        if (handoff) pendingHandoff = null;
        this.error = undefined;
        this.message = undefined;

        if (this.tab === "procedures") {
            this.registerPath = handoff?.registerPath;
            this.initialName = handoff?.initialName;
            this.loading = false;
            return;
        }

        if (handoff?.state) {
            this.state = handoff.state;
            this.loading = false;
        } else {
            this.loading = true;
            await this.call(() => appBlocksRequest("code"));
            this.loading = false;
        }

        if (this.tab === "classes") {
            if (handoff?.openPath) {
                this.open = undefined;
                await this.openFile(handoff.openPath, handoff.line, handoff.column);
            } else if (this.open) {
                const owned = new Set((this.state?.procedures ?? []).map(p => p.codePath?.toLowerCase()).filter(Boolean));
                const exists = (this.state?.entries ?? []).some(e => !e.isFolder && e.path === this.open.path) && !owned.has(this.open.path.toLowerCase());
                if (!exists) { this.open = undefined; this.draft = undefined; this.subview = "empty"; }
                else this.subview = "file";
            }
            if (handoff?.message) this.message = handoff.message;
            if (handoff?.error) this.error = handoff.error;
        } else if (this.tab === "wizard" && this.state?.canEdit) {
            await this.initWizard(handoff?.folder ?? this.folder);
        }
    }
    async call(action, done) {
        this.busy = true; this.error = undefined; this.message = undefined;
        try {
            const result = await action();
            if (result?.entries) { this.state = result; forgetCatalogue(this.auth); }
            if (done) await done(result);
            return result;
        }
        catch (error) { this.error = error.message; }
        finally { this.busy = false; }
    }
    async load() {
        this.loading = true;
        await this.call(() => appBlocksRequest("code"));
        this.loading = false;
    }
    proceduresChanged(event) {
        this.procedureEntries = event.detail.map(e => ({ ...e.definition, state: e.state }));
        if (this.open && this.procedureEntries.some(p => p.codePath === this.open.path)) {
            this.open = undefined;
            this.draft = undefined;
            this.subview = "empty";
        }
        forgetCatalogue(this.auth);
    }
    openSourceLocation(path, line, column) {
        const procedures = this.procedureEntries ?? this.state?.procedures ?? [];
        const owner = procedures.find(p => p.codePath?.toLowerCase() === path.toLowerCase());
        if (owner) {
            this.navigateToTab("procedures", { initialName: owner.name });
            return;
        }
        if (this.tab === "classes") {
            void this.openFile(path, line, column);
            return;
        }
        this.navigateToTab("classes", { state: this.state, openPath: path, line, column });
    }
    async openFile(path, line, column) {
        if (this.open?.path !== path && !this.canLeave()) return;
        this.renameTarget = undefined;
        if (this.open?.path !== path) await this.call(() => appBlocksRequest(`code/file?path=${encodeURIComponent(path)}`), file => {
            this.open = file; this.draft = file.content; this.subview = "file";
        });
        if (this.open?.path === path) {
            this.subview = "file"; await this.updateComplete;
            this.reveal(line, column); this.mark();
        }
    }
    reveal(line, column) {
        const editor = this.renderRoot.querySelector("umb-code-editor#source")?.editor?.monacoEditor;
        if (!editor || !line) return;
        editor.revealLineInCenter(line); editor.setPosition({ lineNumber: line, column: column || 1 }); editor.focus();
    }
    /** Shows the open file's compiler messages in the editor as well as in the Compilation view. */
    async mark() {
        const editor = this.renderRoot.querySelector("umb-code-editor#source")?.editor?.monacoEditor;
        const model = editor?.getModel();
        if (!model) return;
        const { monaco } = await import("@umbraco-cms/backoffice/external/monaco-editor");
        const severity = { error: monaco.MarkerSeverity.Error, warning: monaco.MarkerSeverity.Warning, info: monaco.MarkerSeverity.Info };
        monaco.editor.setModelMarkers(model, "appblocks", (this.state?.compile.diagnostics ?? []).filter(d => d.file === this.open?.path && d.line > 0).map(d => ({
            severity: severity[d.severity], message: `${d.id}: ${d.message}`, startLineNumber: d.line, startColumn: d.column, endLineNumber: d.line, endColumn: model.getLineMaxColumn(d.line),
        })));
    }
    async save() {
        if (!this.open || !this.state?.canEdit) return;
        const path = this.open.path, content = this.draft;
        await this.call(() => appBlocksRequest("code/file", { path, content }), state => {
            this.open = { path, content };
            this.report(state, "Saved.");
            return this.mark();
        });
    }
    describeCompile(state, done) {
        const compile = state.compile;
        const errors = compile.diagnostics.filter(d => d.severity === "error" && !d.id.startsWith("AB")).length;
        return compile.succeeded
            ? { message: `${done} The folder compiled; ${compile.classes.length} class${compile.classes.length === 1 ? "" : "es"} in use.` }
            : { error: `${done} The folder does not compile (${errors} error${errors === 1 ? "" : "s"}), so the classes compiled before stay in use.` };
    }
    /** Says what a change did to the compiled classes: a notice when the folder compiled, an alert when the earlier classes stay in use. */
    report(state, done) {
        const outcome = this.describeCompile(state, done);
        this.message = outcome.message;
        this.error = outcome.error;
    }
    async createFile(path, content, starter) {
        await this.call(() => appBlocksRequest("code/file/new", { path, content, starter, className: starter ? className(path.split("/").at(-1)) : undefined }), async state => {
            const outcome = this.describeCompile(state, `Created ${path}.`);
            if (this.tab !== "classes") {
                this.navigateToTab("classes", { state, openPath: path, ...outcome });
                return;
            }
            this.open = undefined;
            await this.openFile(path);
            this.message = outcome.message;
            this.error = outcome.error;
        });
    }
    startNewFolder() {
        this.folderPrompt = true;
        this.folderDraft = this.folder ? `${this.folder}/` : "";
    }
    async submitNewFolder(event) {
        event.preventDefault();
        const path = (this.folderDraft ?? "").trim();
        if (!path) return;
        await this.call(() => appBlocksRequest("code/folder", { path }), () => {
            this.folder = path.replace(/\/+$/, "");
            this.folderPrompt = false;
            this.message = `Created the folder ${path}.`;
        });
    }
    startRename(path) {
        this.renameTarget = path;
        this.renameDraft = path;
    }
    async submitRename(event) {
        event.preventDefault();
        const path = this.renameTarget, to = (this.renameDraft ?? "").trim();
        if (!path || !to || to === path || !this.canLeave()) { this.renameTarget = undefined; return; }
        await this.call(() => appBlocksRequest("code/rename", { from: path, to }), async () => {
            this.renameTarget = undefined;
            this.message = `Renamed ${path} to ${to}.`;
            if (this.open?.path === path) { this.open = undefined; await this.openFile(to); this.message = `Renamed ${path} to ${to}.`; }
            else if (this.open?.path.startsWith(path + "/")) { const moved = to + this.open.path.slice(path.length); this.open = undefined; await this.openFile(moved); this.message = `Renamed ${path} to ${to}.`; }
        });
    }
    async remove(path) {
        if (!confirm(`Delete ${path}${path.endsWith(".cs") ? "" : " and everything in it"}? The classes it holds stop being used.`)) return;
        await this.call(() => appBlocksRequest("code/delete", { path }), () => {
            if (this.open && (this.open.path === path || this.open.path.startsWith(path + "/"))) { this.open = undefined; this.subview = "empty"; }
            this.message = `Deleted ${path}.`;
        });
    }
    startNew() {
        if (!this.canLeave()) return;
        this.subview = "new";
        this.newPath = `${this.folder ? this.folder + "/" : ""}NewClass.cs`;
        this.error = undefined;
        this.message = undefined;
    }
    // The wizard: each answer loads the next step's choices.
    async initWizard(initialFolder = this.folder) {
        this.wizard = {
            step: "connection", recipe: "formClass", access: "notPublic", connections: [], tables: [], dataSources: [],
            groups: { memberGroups: [], userGroups: [] }, read: { member: [], user: [] }, write: { member: [], user: [] },
            anonymous: false, folder: initialFolder,
        };
        await this.call(async () => {
            const [connections, groups] = await Promise.all([appBlocksRequest("connections"), appBlocksRequest("code/wizard/groups")]);
            this.wizard = { ...this.wizard, connections, groups };
        });
    }
    setWizard(changes) { this.wizard = { ...this.wizard, ...changes, preview: undefined }; }
    async chooseConnection(connection) {
        this.setWizard({ connection, table: "", tables: [] });
        if (connection) await this.call(async () => this.setWizard({ tables: await appBlocksRequest(`tables?connection=${encodeURIComponent(connection)}`) }));
    }
    async chooseTable(table) {
        this.setWizard({ table });
        await this.suggest();
    }
    async chooseRecipe(recipe) {
        this.setWizard({ recipe });
        await this.suggest();
    }
    async suggest() {
        const { connection, table, recipe } = this.wizard;
        if (!table) return;
        await this.call(async () => {
            const [names, dataSources] = await Promise.all([appBlocksRequest(`code/wizard/suggest?table=${encodeURIComponent(table)}&recipe=${recipe}`),
                recipe === "backingClass" ? appBlocksRequest(`code/wizard/data-sources?connection=${encodeURIComponent(connection)}&table=${encodeURIComponent(table)}`) : []]);
            this.setWizard({ className: names.className, alias: names.alias, dataSources, dataSource: dataSources[0]?.alias ?? "" });
        });
    }
    toggleGroup(list, kind, group, on) {
        const current = this.wizard[list][kind].filter(g => g !== group);
        this.setWizard({ [list]: { ...this.wizard[list], [kind]: on ? [...current, group] : current } });
    }
    recipeRequest() {
        const w = this.wizard, specific = w.access === "specificGroups";
        return { connection: w.connection, table: w.table, recipe: w.recipe, access: w.access, className: w.className ?? "", alias: w.alias ?? "", folder: w.folder ?? "",
            readMemberGroups: specific ? w.read.member : [], readUserGroups: specific ? w.read.user : [], writeMemberGroups: w.write.member, writeUserGroups: w.write.user,
            allowAnonymousWrites: w.access === "public" && w.anonymous && !w.write.member.length && !w.write.user.length, dataSource: w.recipe === "backingClass" ? w.dataSource : null };
    }
    async preview() {
        const form = this.renderRoot.querySelector("form.wizard");
        if (!form?.reportValidity()) return;
        await this.call(async () => { this.wizard = { ...this.wizard, preview: await appBlocksRequest("code/wizard/preview", this.recipeRequest()) }; });
    }
    renderReadOnly() {
        return html`<div class="readonly" role="note"><strong>Read-only.</strong> ${this.state?.availability?.reason ?? "Editing is disabled by AppBlocks:Code:ReadOnly."}</div>`;
    }
    renderTree() {
        const procedures = this.procedureEntries ?? this.state?.procedures ?? [];
        const owned = new Set(procedures.map(p => p.codePath?.toLowerCase()).filter(Boolean));
        const rawEntries = this.state?.entries ?? [];
        const unowned = rawEntries.filter(e => !owned.has(e.path.toLowerCase()));
        const allEntries = unowned.filter(e => {
            if (!e.isFolder || this.folder === e.path) return true;
            const prefix = e.path.toLowerCase() + "/";
            const hasOwned = [...owned].some(p => p.startsWith(prefix));
            const hasUnowned = unowned.some(other => other !== e && other.path.toLowerCase().startsWith(prefix));
            return !hasOwned || hasUnowned;
        });
        const query = (this.treeFilter ?? "").trim().toLowerCase();
        const entries = query ? allEntries.filter(e => e.path.toLowerCase().includes(query)) : allEntries;
        const editable = this.state?.canEdit;
        const showFilter = allEntries.length > 5 || query.length > 0;
        return html`<uui-box class="panel"><nav class="tree" aria-label="C# files">
            <div class="section-label" style="margin-top:0">C# files</div>
            <div class="actions">
                <button class="primary" ?disabled=${!editable || this.busy} @click=${this.startNew}>New file</button>
                <button ?disabled=${!editable || this.busy} @click=${this.startNewFolder}>New folder</button>
            </div>
            ${this.folderPrompt ? html`<form class="inline-form" @submit=${this.submitNewFolder}>
                <label for="new-folder-path">Folder path</label>
                <input id="new-folder-path" type="text" required placeholder="Orders" .value=${this.folderDraft ?? ""}
                    @input=${event => this.folderDraft = event.target.value}
                    @keydown=${event => { if (event.key === "Escape") this.folderPrompt = false; }}>
                <div class="actions">
                    <button class="primary subtle" type="submit" ?disabled=${this.busy}>Create</button>
                    <button class="subtle" type="button" @click=${() => this.folderPrompt = false}>Cancel</button>
                </div>
            </form>` : ""}
            <div class="folder-note"><code>${this.state?.folder}</code>${this.folder ? html` · into <strong>${this.folder}</strong>
                <button class="subtle" @click=${() => this.folder = ""}>Top folder</button>` : ""}</div>
            ${showFilter ? html`<input class="tree-filter" type="search" aria-label="Filter C# files" placeholder="Filter files…"
                .value=${this.treeFilter} @input=${event => this.treeFilter = event.target.value}>` : ""}
            ${entries.length ? html`<ul>${entries.map(entry => {
                const depth = entry.path.split("/").length - 1, name = entry.path.split("/").at(-1);
                return html`<li style="padding-left:${depth * 14}px">${entry.isFolder
                    ? html`<button class="folder ${this.folder === entry.path ? "selected-folder" : ""}" title="New files go in this folder" @click=${() => this.folder = this.folder === entry.path ? "" : entry.path}><umb-icon name="icon-folder" aria-hidden="true"></umb-icon><span class="item-name">${name}</span></button>`
                    : html`<button aria-current=${this.subview === "file" && this.open?.path === entry.path} @click=${() => this.openFile(entry.path)}><umb-icon name="icon-document" aria-hidden="true"></umb-icon><span class="item-name">${name}</span></button>`}</li>`;
            })}</ul>` : query ? html`<p>No matching files.</p>` : html`<p>No C# files yet.${editable ? " Create one from a starter, or use the Class wizard to generate one from a table." : ""}</p>`}
        </nav></uui-box>`;
    }
    renderFile() {
        const editable = this.state?.canEdit;
        const diagnostics = (this.state?.compile?.diagnostics ?? []).filter(d => d.file === this.open.path);
        return html`<div class="file-toolbar">
                <span class="path">${this.open.path}${this.dirty ? html`<span class="badge warn">Unsaved</span>` : ""}</span>
                <button class="primary" ?disabled=${!editable || this.busy || !this.dirty} @click=${this.save}>Save</button>
                <button ?disabled=${!editable || this.busy} @click=${() => this.startRename(this.open.path)}>Rename</button>
                <button ?disabled=${!editable || this.busy || this.dirty} @click=${() => this.navigateToTab("procedures", { registerPath: this.open.path })}>Register as procedure</button>
                <button ?disabled=${!editable || this.busy} @click=${() => this.remove(this.open.path)}>Delete</button>
            </div>
            ${this.renameTarget === this.open.path ? html`<form class="inline-form" @submit=${this.submitRename}>
                <label for="rename-file-path">Move or rename ${this.open.path} to</label>
                <input id="rename-file-path" type="text" required pattern=${newFilePattern} .value=${this.renameDraft ?? ""}
                    @input=${event => this.renameDraft = event.target.value}
                    @keydown=${event => { if (event.key === "Escape") this.renameTarget = undefined; }}>
                <div class="actions">
                    <button class="primary subtle" type="submit" ?disabled=${this.busy || !this.renameDraft || this.renameDraft === this.open.path}>Confirm rename</button>
                    <button class="subtle" type="button" @click=${() => this.renameTarget = undefined}>Cancel</button>
                </div>
            </form>` : ""}
            ${diagnostics.length ? html`<ul class="file-diagnostics" aria-label="Open file compiler messages">${diagnostics.map(d => html`<li>
                <span class="badge ${d.severity === "error" ? "failed" : "warn"}">${d.severity}</span>
                ${d.line > 0 ? html`<button type="button" @click=${() => this.reveal(d.line, d.column)}>Line ${d.line}:${d.column}</button>` : ""}
                <strong>${d.id}</strong>: ${d.message}
            </li>`)}</ul>` : ""}
            <umb-code-editor id="source" language="csharp" label=${`C# source of ${this.open.path}`} .code=${this.draft} ?readonly=${!editable}
                @input=${event => { this.draft = event.target.code; }} @loaded=${() => this.mark()}
                @keydown=${event => { if ((event.ctrlKey || event.metaKey) && event.key === "s") { event.preventDefault(); void this.save(); } }}></umb-code-editor>`;
    }
    renderNew() {
        return html`<h2>New C# file</h2>
            <p>Start from a clean extension-point template, or generate a table-backed class in the Class wizard.</p>
            <form @submit=${event => { event.preventDefault(); void this.createFile(this.newPath, undefined, event.currentTarget.elements.starter.value); }}>
                <label for="starter">Starter</label><select id="starter" name="starter"><option value="blank">Blank class</option><option value="form">Form class</option><option value="backing">Data source backing class</option><option value="policy">Scoped data source policy</option><option value="procedurePolicy">Procedure policy</option><option value="variables">Bind variable provider</option></select>
                <label for="new-path">Path</label><input id="new-path" type="text" required pattern=${newFilePattern} .value=${this.newPath} @input=${event => this.newPath = event.target.value}>
                <p>Inside <code>${this.state?.folder}</code>, ending in <code>.cs</code>, such as <code>Orders/OrderRules.cs</code>. Folders are created as needed.</p>
                <div class="actions">
                    <button class="primary" type="submit" ?disabled=${this.busy}>Create file</button>
                    <button type="button" @click=${() => this.navigateToTab("wizard", { folder: this.folder })}>Use the wizard</button>
                    <button type="button" @click=${() => this.subview = this.open ? "file" : "empty"}>Cancel</button>
                </div>
            </form>`;
    }
    renderClassesEmpty() {
        const editable = this.state?.canEdit;
        return html`<div class="empty-editor">
            <h2>C# extension classes</h2>
            <p>Classes implementing <code>IFormResource</code>, <code>IDataSourceHandler</code>, <code>IDataSourcePolicy</code>, <code>IProcedurePolicy</code> or <code>IBindVariableProvider</code> are compiled into the running site with Roslyn and registered beside the site's own classes.</p>
            ${editable ? html`<div class="actions">
                <button class="primary" @click=${this.startNew}>New file</button>
                <button @click=${() => this.navigateToTab("wizard", { folder: this.folder })}>Open Class wizard</button>
            </div>` : ""}
        </div>`;
    }
    renderClassesTab() {
        const compile = this.state?.compile;
        const diagnosticsCount = compile?.diagnostics?.length ?? 0;
        return html`
            ${this.state.canEdit ? html`<div class="top-bar">
                <p>Runtime-compiled C# classes in <code>${this.state.folder}</code> run with the site's full rights. Site-compiled classes keep any alias they share.</p>
                ${compile ? html`<span class="compile-pill">
                    ${this.state.availability?.available === false ? html`<span class="badge">Compiler unavailable</span>`
                        : !compile.attempted ? html`<span class="badge">Nothing compiled yet</span>`
                        : compile.succeeded ? html`<span class="badge ok">Compiled · ${compile.classes.length} class${compile.classes.length === 1 ? "" : "es"}</span>`
                        : html`<span class="badge failed">Does not compile</span>`}
                    ${diagnosticsCount ? html`<span class="badge warn">${diagnosticsCount} message${diagnosticsCount === 1 ? "" : "s"}</span>` : ""}
                    <a href=${this.viewUrl("compilation")}>Compilation</a>
                </span>` : ""}
            </div>` : this.renderReadOnly()}
            <div class="classes-layout">
                ${this.renderTree()}
                <uui-box class="panel"><section aria-label="Editor">
                    ${this.subview === "file" && this.open ? this.renderFile() : this.subview === "new" ? this.renderNew() : this.renderClassesEmpty()}
                </section></uui-box>
            </div>
        `;
    }
    renderGroups(list, kind, options, legend) {
        if (!options.length) return html`<fieldset><legend>${legend}</legend><p>There are none on this site.</p></fieldset>`;
        return html`<fieldset><legend>${legend}</legend><div class="groups">${options.map(option => {
            const value = kind === "member" ? option : option.alias, label = kind === "member" ? option : `${option.name} (${option.alias})`;
            return html`<label class="choice"><input type="checkbox" .checked=${this.wizard[list][kind].includes(value)} @change=${event => this.toggleGroup(list, kind, value, event.target.checked)}>${label}</label>`;
        })}</div></fieldset>`;
    }
    renderWizardTab() {
        if (!this.state.canEdit) {
            return html`${this.renderReadOnly()}<uui-box class="panel"><h2>Class wizard</h2><p>Enable C# editing on a development site to generate form classes and data source backing classes from database tables.</p></uui-box>`;
        }
        const w = this.wizard;
        if (!w) return html`<p role="status">Loading wizard…</p>`;
        const writeGroups = w.write.member.length + w.write.user.length > 0;
        return html`<uui-box class="panel">
            <div class="toolbar">
                <div>
                    <h2>Class wizard</h2>
                    <p>Generate a form class with create, read, update and delete for a table, or a backing class for a SQL data source on it, with caller checks built in.</p>
                </div>
            </div>
            <form class="wizard" @submit=${event => { event.preventDefault(); void this.preview(); }}>
                <div class="wizard-step">
                    <h3>1. Connection and table</h3>
                    <div class="wizard-grid">
                        <div>
                            <label for="wizard-connection">Connection</label>
                            <select id="wizard-connection" required .value=${w.connection ?? ""} @change=${event => this.chooseConnection(event.target.value)}>
                                <option value="">Choose a connection</option>${w.connections.map(c => html`<option value=${c.name} ?selected=${w.connection === c.name}>${c.label}</option>`)}
                            </select>
                        </div>
                        <div>
                            <label for="wizard-table">Table or view</label>
                            <select id="wizard-table" required ?disabled=${!w.connection} .value=${w.table ?? ""} @change=${event => this.chooseTable(event.target.value)}>
                                <option value="">${w.connection && !w.tables.length ? "No tables found" : "Choose a table or view"}</option>${w.tables.map(t => html`<option value=${t.value} ?selected=${w.table === t.value}>${t.name}</option>`)}
                            </select>
                        </div>
                    </div>
                </div>
                <div class="wizard-step">
                    <h3>2. Recipe</h3>
                    <label class="choice"><input type="radio" name="recipe" value="formClass" .checked=${w.recipe === "formClass"} @change=${() => this.chooseRecipe("formClass")}><span>Form class<small>Owns create, read, update and delete for the table, with optional checksum checking. Pick it in a form's Form Interface.</small></span></label>
                    <label class="choice"><input type="radio" name="recipe" value="backingClass" .checked=${w.recipe === "backingClass"} @change=${() => this.chooseRecipe("backingClass")}><span>Backing class<small>Runs around the reads and writes of a SQL data source on the table. Pick it in the data source's Backing class.</small></span></label>
                    ${w.recipe === "backingClass" ? html`<label for="wizard-data-source">Data source</label><select id="wizard-data-source" .value=${w.dataSource ?? ""} @change=${event => this.setWizard({ dataSource: event.target.value })}>
                        <option value="">None yet: list the table's columns</option>${w.dataSources.map(d => html`<option value=${d.alias} ?selected=${w.dataSource === d.alias}>${d.name} (${d.alias})</option>`)}</select>` : ""}
                </div>
                <div class="wizard-step">
                    <h3>3. Access</h3>
                    ${accessChoices.map(([value, label, hint]) => html`<label class="choice"><input type="radio" name="access" value=${value} .checked=${w.access === value} @change=${() => this.setWizard({ access: value })}><span>${label}<small>${hint}</small></span></label>`)}
                    ${w.access === "specificGroups" ? html`${this.renderGroups("read", "member", w.groups.memberGroups, "Read Member groups")}${this.renderGroups("read", "user", w.groups.userGroups, "Read User groups")}` : ""}
                    ${this.renderGroups("write", "member", w.groups.memberGroups, "Write Member groups")}${this.renderGroups("write", "user", w.groups.userGroups, "Write User groups")}
                    <p>With no write groups, any account that may read may also write. With write groups, only their members may.</p>
                    ${w.access === "public" ? html`<label class="choice"><input type="checkbox" .checked=${w.anonymous} ?disabled=${writeGroups} @change=${event => this.setWizard({ anonymous: event.target.checked })}><span>Allow anonymous writes<small>Visitors without an account may create, change and delete records too. Not with write groups.</small></span></label>` : ""}
                </div>
                <div class="wizard-step">
                    <h3>4. Names</h3>
                    <div class="wizard-grid">
                        <div>
                            <label for="wizard-class">Class name</label>
                            <input id="wizard-class" type="text" required pattern="[A-Za-z_][A-Za-z0-9_]{0,63}" .value=${w.className ?? ""} @input=${event => this.setWizard({ className: event.target.value })}>
                        </div>
                        <div>
                            <label for="wizard-alias">Alias</label>
                            <input id="wizard-alias" type="text" required pattern="[A-Za-z][A-Za-z0-9._\\-]{0,63}" .value=${w.alias ?? ""} @input=${event => this.setWizard({ alias: event.target.value })}>
                        </div>
                        <div>
                            <label for="wizard-folder">Folder</label>
                            <input id="wizard-folder" type="text" .value=${w.folder ?? ""} placeholder="The top of the C# folder" @input=${event => this.setWizard({ folder: event.target.value })}>
                        </div>
                    </div>
                    <div class="actions">
                        <button class="primary" type="submit" ?disabled=${this.busy}>Preview</button>
                        <button type="button" ?disabled=${this.busy} @click=${() => this.initWizard("")}>Reset</button>
                    </div>
                </div>
            </form>
            ${w.preview ? html`<div class="wizard-step">
                <h3>5. Preview</h3>
                <p><code>${w.preview.path}</code> — review the generated source before saving: this code compiles into the running site as soon as it is created.</p>
                <umb-code-editor class="preview" language="csharp" label="Preview of the generated class" .code=${w.preview.content} readonly></umb-code-editor>
                <div class="actions"><button class="primary" ?disabled=${this.busy} @click=${() => this.createFile(w.preview.path, w.preview.content)}>Create file</button></div>
            </div>` : ""}
        </uui-box>`;
    }
    renderCompilationTab() {
        const compile = this.state?.compile;
        if (!compile) return "";
        const at = value => value ? new Date(value).toLocaleString() : "";
        return html`
            ${!this.state.canEdit ? this.renderReadOnly() : ""}
            <uui-box class="panel">
                <section aria-label="Compilation">
                    <div class="toolbar">
                        <div>
                            <div class="actions" style="margin:0 0 4px">
                                <h2 style="margin:0">Compilation</h2>
                                ${this.state.availability?.available === false ? html`<span class="badge">Compiler unavailable</span>`
                                    : !compile.attempted ? html`<span class="badge">Nothing compiled yet</span>`
                                    : compile.succeeded ? html`<span class="badge ok">Compiled</span>`
                                    : html`<span class="badge failed">Does not compile</span>`}
                            </div>
                            <p>${compile.generation ? `Generation ${compile.generation} in use since ${at(compile.compiled)}.` : "Runtime C# compilation status, diagnostics and active extension classes."}</p>
                        </div>
                        <div class="actions">
                            ${this.state.canEdit ? html`<button class="primary" ?disabled=${this.busy} @click=${() => this.call(() => appBlocksRequest("code/compile", {}), state => this.report(state, "Compiled again."))}>Compile again</button>` : ""}
                            <button ?disabled=${this.busy} @click=${this.load}>Refresh</button>
                        </div>
                    </div>
                    <dl class="compile-facts">
                        <dt>C# folder</dt><dd><code>${this.state.folder}</code></dd>
                        ${this.state.package ? html`<dt>Compiler</dt><dd><code>${this.state.package}${this.state.availability?.version ? ` (${this.state.availability.version})` : ""}</code></dd>` : ""}
                        ${compile.attempted ? html`<dt>Last compile attempt</dt><dd>${at(compile.attempted)}</dd>` : ""}
                    </dl>
                    <h3>Compiler messages</h3>
                    ${compile.diagnostics.length ? html`<table aria-label="Compiler messages"><thead><tr><th>Severity</th><th>Where</th><th>Code</th><th>Message</th></tr></thead><tbody>${compile.diagnostics.map(d => html`<tr class=${d.severity === "error" ? "error-row" : ""}>
                        <td>${d.severity}</td><td class="where">${d.file ? html`<button @click=${() => this.openSourceLocation(d.file, d.line, d.column)}>${d.file}(${d.line},${d.column})</button>` : ""}</td><td>${d.id}</td><td>${d.message}</td></tr>`)}</tbody></table>`
                        : html`<p>${compile.attempted ? "No errors or warnings." : "No compilation has run yet."}</p>`}
                    <h3>Classes in use</h3>
                    ${compile.classes.length ? html`<table aria-label="Classes in use"><thead><tr><th>Class</th><th>Extension point</th><th>Alias</th></tr></thead><tbody>${compile.classes.map(c => html`<tr><td class="type-link">${c.file ? html`<button @click=${() => this.openSourceLocation(c.file, c.line, 1)}>${c.type}</button>` : c.type}</td><td>${c.extensionPoint}</td><td>${c.alias ?? ""}</td></tr>`)}</tbody></table>`
                        : html`<p>No runtime-compiled extension classes are currently active.</p>`}
                </section>
            </uui-box>
        `;
    }
    render() {
        return html`<umb-body-layout>
            <div aria-live="polite">${this.error ? html`<div class="error" role="alert">${this.error}</div>` : ""}${this.message ? html`<div class="notice" role="status">${this.message}</div>` : ""}</div>
            ${!this.ready ? html`<p role="status">Loading…</p>`
                : this.tab === "procedures" ? html`<uui-box class="panel"><appblocks-procedures .registerPath=${this.registerPath} .initialName=${this.initialName} @procedures-changed=${this.proceduresChanged}></appblocks-procedures></uui-box>`
                : this.loading ? html`<p role="status">Loading the C# folder…</p>`
                : !this.state ? ""
                : this.tab === "classes" ? this.renderClassesTab()
                : this.tab === "wizard" ? this.renderWizardTab()
                : this.tab === "compilation" ? this.renderCompilationTab() : ""}
        </umb-body-layout>`;
    }
}
customElements.define("appblocks-code", CodeWorkspace);
