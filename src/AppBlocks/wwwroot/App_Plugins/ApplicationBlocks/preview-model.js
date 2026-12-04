// These are authoring representations. They never execute form classes, SQL, scripts or report actions.
export const escape = value => String(value ?? "").replace(/[&<>"']/g, c => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;", "'": "&#39;" })[c]);
export function json(value) {
    if (typeof value !== "string") return value;
    try { return JSON.parse(value); } catch { return value; }
}
export const richText = value => typeof value === "string" ? value : value?.markup ?? "";
export const note = text => `<p class="preview-note">${escape(text)}</p>`;
export const heading = text => text ? `<h3>${escape(text)}</h3>` : "";
export const button = text => `<button type="button" disabled>${escape(text)}</button>`;
export function values(item, culture) {
    const result = {};
    for (const property of item?.values ?? []) {
        if (!property.culture && !property.segment) result[property.alias] = property.value;
    }
    if (culture) for (const property of item?.values ?? []) {
        if (property.culture === culture && !property.segment) result[property.alias] = property.value;
    }
    return result;
}
export function listItems(value, culture) {
    const block = json(value);
    const layout = block?.layout?.["Umbraco.BlockList"] ?? block?.layout?.["Umbraco.SingleBlock"] ?? [];
    return layout.map(item => values(block.contentData?.find(data => data.key === item.contentKey), culture));
}
export function table(columns, message = "Rows appear on the page for the permitted visitor.") {
    const names = columns.length ? columns : ["Column", "Value"];
    return `<table><thead><tr>${names.map(name => `<th>${escape(name)}</th>`).join("")}</tr></thead><tbody><tr><td colspan="${names.length}">${escape(message)}</td></tr></tbody></table>`;
}

// A field block's preview: the frame every field has, its label, required mark and help, around the control its pack draws, with
// notes for a hidden or read-only field.
export function fieldFrame(content, input) {
    const label = content.label || content.field || "Choose a field";
    return `<div class="app-form-field"><label>${escape(label)}${content.required ? " *" : ""}</label>${input}<small>${escape(content.helpText)}</small></div>`
        + (content.hidden ? note("Hidden field — not displayed on the page.") : "")
        + (content.readOnly ? note("Read only") : "");
}

export function renderAppBlock(alias, content = {}, settings = {}, nested = () => "", culture) {
    const title = heading(content.heading);
    const help = content.helpText ? note(content.helpText) : "";
    switch (alias) {
        case "appForm": {
            const config = listItems(content.formInterface, culture)[0] ?? {};
            return title + note(`Form${[true, 1, "1", "true"].includes(content.sidePanel) ? " · Sidebar" : ""} · ${config.resource || "Choose a form class"}${config.viewOnly ? " · View only" : ""}`);
        }
        case "appFormInterface": return `<dl><dt>Form class</dt><dd>${escape(content.resource || "Not selected")}</dd><dt>Record key parameter</dt><dd>${escape(content.keyParameter || "id")}</dd><dt>Mode</dt><dd>${content.viewOnly ? "View only" : "Edit"}</dd></dl>`;
        case "appFormsContainer": return nested(content.forms) || note("Add forms to this container.");
        case "appActions": return `<div class="app-form-actions">${button(content.saveLabel || "Save")}${button(content.cancelLabel || "Cancel")}${button(content.deleteLabel || "Delete")}</div>`;
        case "appTabular": return title + help + table(String(content.fields || "").split(/[,\n]/).map(s => s.trim()).filter(Boolean), content.emptyMessage || "Rows from the configured data source") + (content.hideAdd ? "" : button(content.addLabel || "Add row")) + button(content.saveLabel || "Save");
        default: return note(`Preview unavailable for ${alias}.`);
    }
}
