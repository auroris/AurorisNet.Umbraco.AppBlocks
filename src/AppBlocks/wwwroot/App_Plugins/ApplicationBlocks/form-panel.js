import { mountForm } from "./forms.js";
import { attachmentsFor } from "./form-coordination.js";
import { t } from "./runtime-text.js";

// Panels detach their original forms, including script elements, after deferred scripts have run.
const initialScripts = new Set([...document.scripts].filter(script => script.src).map(script => script.src));
const runtimeUrl = new URL("./runtime.js", import.meta.url).href;
const nonce = [...document.scripts].find(script => script.src.split(/[?#]/, 1)[0] === runtimeUrl)?.nonce;
const loading = new Map();

function addAsset(element, url, before = null) {
    if (loading.has(url)) return loading.get(url);
    if (nonce) element.nonce = nonce;
    const loaded = new Promise((resolve, reject) => {
        element.addEventListener("load", resolve, { once: true });
        element.addEventListener("error", () => {
            loading.delete(url);
            element.remove();
            reject(new Error("Could not load a form panel asset."));
        }, { once: true });
    });
    loading.set(url, loaded);
    document.head.insertBefore(element, before);
    return loaded;
}

async function loadPanelAssets(response) {
    // The same-origin render declares external URLs in a response header. Never execute scripts found in the fetched HTML.
    const header = response.headers.get("X-AppBlocks-Panel-Assets");
    if (!header) return;
    const { stylesheets, modules, scripts } = JSON.parse(header);
    const urlOf = value => new URL(value, response.url).href;
    const sheets = stylesheets.map(urlOf);
    const existing = [...document.head.querySelectorAll('link[rel~="stylesheet"]')];
    // Keep the server's order, including vendor sheets before runtime.css and inline site styles after it.
    let before = existing.filter(link => sheets.includes(link.href)).at(-1)?.nextSibling ?? null;
    const ready = [];
    for (const url of sheets.reverse()) {
        let link = existing.find(link => link.href === url);
        if (!link) {
            link = document.createElement("link");
            link.rel = "stylesheet";
            link.href = url;
            ready.push(addAsset(link, url, before));
        } else if (loading.has(url)) ready.push(loading.get(url));
        before = link;
    }
    for (const [type, sources] of [["module", modules], ["text/javascript", scripts]]) {
        for (const url of sources.map(urlOf)) {
            if (initialScripts.has(url)) continue;
            const script = document.createElement("script");
            script.type = type;
            script.src = url;
            const loaded = addAsset(script, url);
            // Provider widgets handle their own asynchronous loading, timeout and visitor feedback.
            if (type === "module") ready.push(loaded);
            else loaded.catch(() => {});
        }
    }
    await Promise.all(ready);
}

export function mountFormPanel(dialog, mountChildren) {
    const original = dialog.querySelector("form");
    original.remove();
    const renderedQuery = location.search;
    let session, form, dispose, refresh;

    async function open(url, afterSave) {
        // close() hides the dialog immediately but queues its close event. Finish that session before reopening.
        if (session && !dialog.open) endSession();
        if (session) return;
        session = new AbortController();
        const { signal } = session;
        dialog.showModal();
        dialog.scrollTop = 0;
        let source = original;
        // Umbraco rendered these choices and defaults for the master's address. When the detail key changes,
        // take the form from the published page for that address, including its access checks and language.
        if (dialog.dataset.renderQuery === "true" && url.search !== renderedQuery) {
            const status = document.createElement("p");
            status.className = "app-panel-status";
            status.setAttribute("role", "status");
            status.textContent = t("loading");
            dialog.append(status);
            try {
                const answer = await fetch(url, { signal, mode: "same-origin", credentials: "same-origin", cache: "no-store",
                    headers: { "X-AppBlocks-Panel": dialog.id } });
                if (!answer.ok) throw new Error();
                const page = new DOMParser().parseFromString(await answer.text(), "text/html");
                if (signal.aborted || !dialog.open) return;
                const target = page.getElementById(dialog.id);
                if (target?.matches(".app-block-signin")) { status.textContent = target.textContent; return; }
                source = target?.querySelector("form");
                if (!source) throw new Error();
                await loadPanelAssets(answer);
                if (signal.aborted || !dialog.open) return;
                status.remove();
            } catch {
                if (!signal.aborted) status.textContent = t("formLoadFailed");
                return;
            }
        }
        form = document.importNode(source, true);
        // Assets have been handled separately. Imported script elements never run in the parent document.
        form.querySelectorAll("script").forEach(script => script.remove());
        form.dataset.panelQuery = url.search;
        dialog.append(form);
        form.addEventListener("app-form:loaded", () => {
            if (document.activeElement === dialog.querySelector("[data-panel-close]"))
                form.querySelector("[data-field]:enabled:not([type=hidden], [readonly]), .app-search-select input[role=combobox]:enabled, [data-shuttle-available]:enabled")?.focus();
        }, { once: true });
        const unmountChildren = mountChildren(form);
        const unmountForm = mountForm(form, {
            changed() { refresh = afterSave; },
            saved() { refresh = afterSave; dialog.close(); },
        });
        dispose = () => { unmountForm(); unmountChildren(); };
    }

    function canClose() {
        if (form?.getAttribute("aria-busy") === "true") return false;
        if (attachmentsFor(form).some(block => block.standing() === "working")) {
            window.alert(t("filesWorking"));
            return false;
        }
        return true;
    }
    dialog.addEventListener("click", event => {
        if (!event.target.closest("[data-panel-close], [data-app-cancel]")) return;
        event.preventDefault();
        if (canClose()) dialog.close();
    });
    dialog.addEventListener("cancel", event => { if (!canClose()) event.preventDefault(); });
    function endSession() {
        session?.abort();
        session = null;
        dispose?.();
        // A denied load may have replaced the form with its sign-in notice.
        dialog.querySelector(".app-panel-header").nextElementSibling?.remove();
        if (location.hash === "#" + dialog.id) {
            const url = new URL(location.href);
            url.hash = "";
            history.replaceState(history.state, "", url);
        }
        form = null;
        dispose = null;
        refresh?.();
        refresh = null;
    }
    dialog.addEventListener("close", event => {
        if (event.target === dialog && !dialog.open && session) endSession();
    });
    dialog.addEventListener("app-form:open", event => {
        event.preventDefault();
        /** @type {import("./contracts.js").FormOpenDetail} */
        const detail = event.detail;
        open(detail.url, detail.afterSave);
    });
    const launcher = document.querySelector(`[data-open-panel="${dialog.id}"]`);
    // The report supplies its own Create and Open controls, including their visibility rules.
    if (document.querySelector(`[data-form-panels~="${dialog.id}"]`)) launcher?.parentElement.remove();
    else launcher?.addEventListener("click", () => open(new URL(location.href)));
    // A picked page can be reached directly, including in a new tab.
    const openLinked = () => { if (location.hash === "#" + dialog.id) open(new URL(location.href)); };
    window.addEventListener("hashchange", openLinked);
    // Finish mounting the rest of the page before initializing a linked panel's children.
    queueMicrotask(openLinked);
}
