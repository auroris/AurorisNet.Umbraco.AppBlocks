import { mountForm } from "./forms.js";
import { mountFormPanel } from "./form-panel.js";
import { mountBlocks } from "./form-coordination.js";
import "./tabular.js";

function mountPage() {
    // Panels detach their forms until opened. Mount the remaining child blocks before forms load their first record.
    document.querySelectorAll("dialog[data-app-form-panel]").forEach(dialog => mountFormPanel(dialog, mountBlocks));
    mountBlocks(document);
    document.querySelectorAll("[data-app-form]").forEach(form => mountForm(form));
}

// Deferred module scripts on the page register their blocks before DOMContentLoaded, in either tag order.
const navigation = performance.getEntriesByType("navigation")[0];
if (document.readyState === "complete" || navigation?.domContentLoadedEventStart) mountPage();
else document.addEventListener("DOMContentLoaded", mountPage, { once: true });
