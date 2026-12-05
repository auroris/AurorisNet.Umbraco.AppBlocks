import { mountForm } from "./forms.js";
import { mountFormPanel } from "./form-panel.js";
import { mountBlocks, claimElement, releaseElement } from "./form-coordination.js";

const within = (root, selector) => root.matches?.(selector) ? [root, ...root.querySelectorAll(selector)] : [...root.querySelectorAll(selector)];

/**
 * Mounts the AppBlocks markup under root: its form panels, its blocks and its forms, in that order. The page's own markup is
 * mounted when the page has loaded; a site that adds AppBlocks markup later, such as a tab or a partial page update, calls
 * this with the element that holds it once it is in the document. Calling it again, or for an element inside one already
 * mounted, mounts only what is new, so it is safe to call after every update. The function returned releases the forms
 * this call mounted and every block mounted under root; call it before taking that markup out of the page. A form panel
 * stays mounted for the life of the page.
 * @param {ParentNode} [root]
 * @returns {() => void}
 */
export function mount(root = document) {
    // Panels detach their forms until opened. Mount the remaining child blocks before forms load their first record.
    for (const dialog of within(root, "dialog[data-app-form-panel]")) if (claimElement(dialog, "panel")) mountFormPanel(dialog, mountBlocks);
    const releaseBlocks = mountBlocks(root);
    const disposers = [];
    for (const form of within(root, "[data-app-form]")) {
        if (!claimElement(form, "form")) continue;
        const dispose = mountForm(form);
        disposers.push(() => { releaseElement(form, "form"); dispose(); });
    }
    return () => { for (const dispose of disposers.splice(0)) dispose(); releaseBlocks(); };
}

// Deferred module scripts on the page register their blocks before DOMContentLoaded, in either tag order.
const navigation = performance.getEntriesByType("navigation")[0];
const mountPage = () => { mount(document); };
if (document.readyState === "complete" || navigation?.domContentLoadedEventStart) mountPage();
else document.addEventListener("DOMContentLoaded", mountPage, { once: true });
