import { t } from "./runtime-text.js";
import { enableReportPrinting } from "./report-print.js";
import { pathBase } from "./data-api.js";
import { signInNotice } from "./runtime-controls.js";
import { registerBlock } from "./form-coordination.js";
// The runtime mounts the page's blocks, this one included, and markup a site adds later through its mount(root). Importing
// it here mounts a page that loads only this module; the runtime's own tag shares the same module.
import "./runtime.js";

// Whether a data source's rule refuses this anonymous visitor, which the page cannot tell as it can a report policy's refusal. Ask
// before building the widget: they get the notice the block shows when the page can tell, rather than the widget's error.
async function refusedAnonymously(template) {
    if (template.dataset.anonymous !== "true") return false;
    const report = template.content.querySelector("interactive-report");
    const url = new URL(report.getAttribute("api-base"), location.href);
    url.pathname += `/${encodeURIComponent(report.getAttribute("report"))}/schema`;
    url.searchParams.set("appPageQuery", location.search);
    try { return [401, 403].includes((await fetch(url)).status); }
    catch { return false; } // Not a refusal: the widget says what went wrong.
}

// Saving views is off on this site. Whoever may set it up is told so, by an answer only they get and no cache keeps.
async function showSetupNote(template) {
    if (!template.dataset.setupNote) return;
    const place = template.parentElement;
    try {
        const answer = await fetch(template.dataset.setupNote);
        if (answer.status !== 200) return;
        const link = document.createElement("a");
        link.href = (await answer.json()).setupUrl; link.textContent = t("reportOpenSetup");
        const note = document.createElement("p");
        note.className = "app-report-setup-note"; note.setAttribute("role", "status");
        note.append(t("reportSetupNote"), " ", link);
        place.prepend(note);
    } catch { /* Only ever a pointer for an administrator; the report works without it. */ }
}

// A report that follows another finds it once, by id, when it loads, so the source's element must be in the document first. One
// promise per report id settles when that report's template has been replaced, or has failed to be. Either side creates the entry:
// a follower placed first in the document mounts before its source does.
const mounted = new Map();
function mountedReport(id) {
    if (!mounted.has(id)) {
        let settle;
        const done = new Promise(resolve => { settle = resolve; });
        mounted.set(id, { done, settle });
    }
    return mounted.get(id);
}

// A document to run again with a fresh cutoff: the reader's parameters stay, and asOf goes, or the record just saved would be missing.
function withoutCutoff(state) {
    if (state) delete state.asOf;
    return state;
}

// One report block: its template becomes the widget, or the sign-in notice. Registered as a block, so it mounts with the
// page and with markup a site mounts later. The function returned stops a mount still under way and its listeners.
export function mountReport(template) {
    const lifetime = new AbortController();
    showReport(template, lifetime.signal);
    return () => lifetime.abort();
}

async function showReport(template, signal) {
    const id = template.dataset.reportId;
    try { await replaceTemplate(template, signal); }
    finally { if (id) mountedReport(id).settle(); }
}

async function replaceTemplate(template, signal) {
    const gone = () => signal.aborted || !template.isConnected;
    // A follower waits for its source to be in the document, when the source is on the page at all. One the page omits, such as
    // one a Security condition leaves out, is not waited for, and the widget says its source is missing.
    const source = template.dataset.parameterSource;
    if (source && document.querySelector(`template[data-report-id="${CSS.escape(source)}"], #${CSS.escape(source)}`)) await mountedReport(source).done;
    if (gone()) return;
    const refused = await refusedAnonymously(template);
    if (gone()) return;
    if (refused) { template.replaceWith(signInNotice(t("reportSignInNotice"))); return; }
    showSetupNote(template);
    const apiBase = template.content.querySelector("interactive-report")?.getAttribute("api-base");
    const reportsBase = apiBase ? new URL(apiBase, location.href).pathname.replace(/\/+$/, "") : `${pathBase}/api/reports`;
    // The widget's module is fetched once, however many reports the page has.
    await import(`${reportsBase}/ui/ir.js`);
    if (gone()) return;
    const report = template.content.querySelector("interactive-report").cloneNode(true);
    const setPageQuery = () => {
        for (const attribute of ["api-base", "download-base"]) {
            const base = report.getAttribute(attribute);
            if (!base) continue;
            const url = new URL(base, location.href);
            url.searchParams.set("appPageQuery", location.search);
            report.setAttribute(attribute, url.toString());
        }
    };
    setPageQuery();
    if (template.dataset.parentParameter) {
        const parent = [...document.querySelectorAll("form[data-app-form]")].find(f => f.dataset.keyParameter === template.dataset.parentParameter);
        parent?.addEventListener("app-form:saved", setPageQuery, { signal });
    }
    const stateKey = `app-report:${template.dataset.stateKey}`;
    try {
        const saved = sessionStorage.getItem(stateKey);
        if (saved) { report.initialDocument = JSON.parse(saved); sessionStorage.removeItem(stateKey); }
    } catch { /* Storage is optional; the published view remains usable. */ }
    const remember = () => {
        try { sessionStorage.setItem(stateKey, JSON.stringify(withoutCutoff(report.getReportDocument()))); } catch { /* No persistence required. */ }
    };
    const openForm = event => {
        if (event.defaultPrevented) return;
        const url = new URL(event.detail.url, location.href);
        const id = url.hash.slice(1);
        if (id && url.origin === location.origin && report.closest("[data-form-panels]")?.dataset.formPanels.split(" ").includes(id)) {
            const panel = document.getElementById(id);
            const opened = panel?.matches("dialog[data-app-form-panel]") && !panel.dispatchEvent(new CustomEvent("app-form:open", { cancelable: true, detail: {
                url, afterSave: () => report.submitReportDocument(withoutCutoff(report.getReportDocument())),
            } }));
            event.preventDefault();
            if (!opened) { remember(); location.assign(url); }
            return;
        }
        remember();
    };
    report.addEventListener("ir-edit", openForm);
    report.addEventListener("ir-create", openForm);
    if (template.dataset.printUrl) report.addEventListener("ir-action", event => {
        if (event.detail?.command !== "app-print") return;
        const key = Object.entries(event.detail.row ?? {}).find(([name]) => name.toLowerCase() === (template.dataset.printKeyColumn ?? "").toLowerCase())?.[1];
        if (key === null || key === undefined) return;
        const url = new URL(template.dataset.printUrl, location.origin);
        url.search = location.search;
        url.searchParams.set(template.dataset.printKeyParameter || "id", String(key));
        window.open(url, "_blank", "noopener");
    });
    // Printing renders and delivers documents for an account, so it is not offered to someone with none, nor on a CSV button.
    if (template.dataset.anonymous !== "true" && !report.hasAttribute("download-only")) enableReportPrinting(report);
    template.replaceWith(report);
}

registerBlock("template[data-app-report]", mountReport);
