import { ApiError, errorText, request } from "./data-api.js";
import { t, dateTimeText, siteTimeZone, todayText } from "./runtime-text.js";
import { blank, truthy, newSubmissionKey, signInNotice, signInNeeded, endpointUrl, toLocalInput, fromLocalInput, retiredOption, otherControls, revealSummary, validityText } from "./runtime-controls.js";
import { mountFieldRules } from "./field-rules.js";
import { detailsFor, attachmentsFor, formPartsFor, setSubmissionKey } from "./form-coordination.js";

// The checks the browser would make on submit, shaped as the server's errors: each field's first failing message under its
// name, in the page's language, from the control a field pack mounted for it or the field itself, and under "" any other control of the form that
// fails, named by its label. checkValidity fires each control's invalid event and shows nothing, so the form shows them.
export function clientErrors(fields, controlOf, others = [], unchangedBlank = () => false) {
    const errors = {};
    const checked = new Set();
    for (const field of fields) {
        const control = controlOf(field)?.control ?? field;
        checked.add(field); checked.add(control);
        const failing = [control, field].find(candidate => candidate.checkValidity?.() === false);
        if (failing?.validity?.valueMissing && unchangedBlank(field)) continue;
        if (failing) (errors[field.dataset.field] ??= []).push(validityText(failing));
    }
    for (const control of others) {
        if (checked.has(control) || control.checkValidity?.() !== false) continue;
        const label = control.labels?.[0]?.textContent.trim();
        (errors[""] ??= []).push(label ? `${label}: ${validityText(control)}` : validityText(control));
    }
    return errors;
}

// A Display value bound to a date-and-time field: a read-only text box, which shows the moment as text on the site's clock.
const shownAsText = field => field.type === "text" && field.dataset.kind === "datetime" && field.dataset.readonly === "true";

// With a site time zone, each date-and-time control names it after itself, so a visitor elsewhere knows which clock it is.
function nameTimeZone(field) {
    // After the row that holds the control and its buttons, when there is one, so the label sits under them.
    const control = field.closest(".app-field-control") ?? field;
    if (!siteTimeZone || field.type !== "datetime-local" || control.parentElement?.querySelector(":scope > .app-time-zone")) return;
    const zone = document.createElement("span");
    zone.className = "app-time-zone"; zone.id = `${field.id}-zone`; zone.textContent = siteTimeZone;
    control.after(zone);
    field.setAttribute("aria-describedby", `${field.getAttribute("aria-describedby") ?? ""} ${zone.id}`.trim());
}

// What a Copy button copies: the field's value as it shows it, a list's chosen labels joined by commas, a Display value's link
// text. A date, time or date-and-time control's value is its stored form, such as 2026-12-10. A list's empty choice, the one
// that shows its placeholder, is no value.
function copyText(field) {
    const cell = field.closest(".app-form-field");
    const shuttle = cell?.querySelector("[data-shuttle-selected]");
    const options = field.tagName === "SELECT" ? field.selectedOptions
        : shuttle ? shuttle.options : cell?.querySelector(".app-search-select select")?.selectedOptions;
    if (options) return [...options].filter(option => option.value !== "").map(option => option.label.trim()).filter(Boolean).join(", ");
    return cell?.querySelector(`[data-display-link="${CSS.escape(field.dataset.field)}"]`)?.textContent ?? field.value;
}

// The address in the page's return parameter, such as the list the visitor opened the record from: a path on this site, or null.
// A value that does not start with one slash, or that resolves to another origin, is no address of this site's.
export function returnAddress(search = location.search) {
    const value = new URLSearchParams(search).get("return");
    if (!value?.startsWith("/") || value.startsWith("//") || value.startsWith("/\\")) return null;
    try {
        const url = new URL(value, location.origin);
        return url.origin === location.origin ? url.pathname + url.search + url.hash : null;
    } catch { return null; }
}

export function mountForm(form, panel) {
    document.addEventListener("keydown", saveOnShortcut);
    // Cancel, and the way out after a delete or a save with no record, lead back to where the page's return parameter says; a
    // sidebar closes instead. A new record's trip to the Return page with its key is unchanged.
    const returnTo = panel ? null : returnAddress();
    if (returnTo) for (const cancel of form.querySelectorAll("[data-app-cancel]")) cancel.href = returnTo;
    const fields = [...form.querySelectorAll("[data-field]")];
    const dateTimes = new Map();
    fields.forEach(nameTimeZone);
    // The parts the form's blocks registered, such as a field pack's controls, which name the field they show (contracts.js FieldControl).
    const parts = formPartsFor(form);
    const controlOf = field => parts.all.find(part => part.field === field);
    const fieldsWithRules = new Set(JSON.parse(form.dataset.fieldRules || "[]").map(rule => rule.field));
    function unchangedBlank(field) {
        const key = field.dataset.field, stored = state.record.values;
        return !!state.record.key && !fieldsWithRules.has(key) && Object.hasOwn(stored, key)
            && !field.value && (stored[key] === null || stored[key] === "");
    }
    const applyRules = mountFieldRules(form, fields, controlOf, field => {
        if (field.type === "checkbox") return field.checked;
        if ((field.type === "datetime-local" || dateTimes.has(field) && shownAsText(field)) && field.value) {
            const original = dateTimes.get(field);
            return original?.shown === field.value ? original.value : fromLocalInput(field.value);
        }
        return field.value;
    });
    const errors = form.querySelector(".app-form-errors");
    const message = form.querySelector(".app-form-message");
    const body = form.querySelector(".app-form-body");
    const anonymous = form.dataset.anonymous === "true";
    let state;
    let busy = false;
    let submissionKey = newSubmissionKey();
    // A hidden field has no message element of its own.
    const errorOf = field => form.querySelector(`#${CSS.escape(field.id)}-error`);
    const requestUrl = (key = null) => endpointUrl(form.dataset.api, key ? [key] : [], {}, form.dataset.panelQuery);
    setSubmissionKey(form, () => submissionKey);
    // The summary's entries by field, so changing a field takes its own away.
    const summaryItems = new Map();
    // Shows messages by field, as the server's errors and clientErrors give them, in the summary and beside each field. focus:
    // the visitor's own action produced them, so focus may move to the first field in error.
    function showErrors(values, { focus = true } = {}) {
        errors.replaceChildren(); summaryItems.clear();
        for (const field of fields) clearField(field);
        if (!values || !Object.keys(values).length) { errors.hidden = true; return; }
        const list = document.createElement("ul");
        for (const [key, entries] of Object.entries(values)) {
            const field = fields.find(input => input.dataset.field === key);
            const control = controlOf(field)?.control ?? field;
            if (control) { control.setAttribute("aria-invalid", "true"); const error = errorOf(field); if (error) error.textContent = entries.join(" "); }
            const items = [];
            for (const text of entries) {
                const item = document.createElement("li");
                // A hidden field cannot take focus, so its message names the field instead of linking to it.
                if (control?.type === "hidden" || control?.closest("[hidden]")) item.textContent = `${field.dataset.label ?? key}: ${text}`;
                else if (control) {
                    const link = document.createElement("a"); link.href = `#${control.id}`; link.textContent = text;
                    // Following the link moves to the field without adding to the history or changing the address.
                    link.addEventListener("click", event => { event.preventDefault(); control.focus(); });
                    item.append(link);
                }
                else item.textContent = text;
                list.append(item); items.push(item);
            }
            if (field) summaryItems.set(field, items);
        }
        // After the visitor's own action, focus goes to the first field in error in the form's order, as the browser's own
        // check would; the summary, an alert, is read as it appears. A failure that names no field leaves focus alone.
        // Looked for once a save under way has enabled the form again.
        errors.append(list); revealSummary(errors);
        if (focus) queueMicrotask(() => fields.map(field => controlOf(field)?.control ?? field)
            .find(control => control.getAttribute("aria-invalid") === "true" && control.type !== "hidden" && !control.closest("[hidden]") && !control.matches(":disabled"))?.focus());
    }
    // A field's own error mark and message; the summary keeps its entry.
    function clearField(field) {
        (controlOf(field)?.control ?? field).removeAttribute("aria-invalid");
        const error = errorOf(field); if (error) error.textContent = "";
    }
    // The field the visitor changed: the field itself, or a control or element a field pack mounted for it.
    const fieldOf = target => fields.find(field => {
        const part = controlOf(field);
        return field === target || part?.control === target || !!part?.root?.contains(target);
    });
    // Changing a field takes away its error, here and in the summary, which hides once nothing is left in it.
    function changed(event) {
        const field = fieldOf(event.target);
        if (!field || !summaryItems.has(field)) return;
        clearField(field);
        for (const item of summaryItems.get(field)) item.remove();
        summaryItems.delete(field);
        if (!errors.querySelector("li")) { errors.replaceChildren(); errors.hidden = true; }
    }
    form.addEventListener("input", changed);
    form.addEventListener("change", changed);
    function display(record) {
        state.record = record;
        for (const field of fields) {
            let value = record.values[field.dataset.field];
            // A new record's empty fields take the block's default, which the server resolved when it rendered the page.
            if (!record.key && blank(value) && field.dataset.default !== undefined) value = field.dataset.default;
            if (field.tagName === "SELECT") {
                field.querySelectorAll("option[data-stored-value]").forEach(option => option.remove());
                const retired = record.key ? retiredOption(field.options, value) : null;
                if (retired) { retired.dataset.storedValue = ""; field.append(retired); }
            }
            if (field.type === "checkbox") field.checked = truthy(value);
            else if (field.type === "datetime-local" && !blank(value)) field.value = toLocalInput(value);
            else if (shownAsText(field) && !blank(value)) field.value = dateTimeText(value);
            else field.value = value ?? "";
            // The minute-level control cannot represent every second, fraction or offset of the stored value, and a Display value
            // shows text; both keep the stored value for the field rules and an unchanged save.
            if (field.type === "datetime-local" || shownAsText(field)) dateTimes.set(field, { shown: field.value, value: blank(value) ? null : value });
            field.disabled = field.dataset.readonly === "true" || !!record.readOnlyFields?.includes(field.dataset.field)
                || !(record.key ? record.capabilities.update : record.capabilities.create);
            controlOf(field)?.display?.(record);
        }
        // Parts that follow the record rather than show one field, such as a Display value's link or an Email link.
        for (const part of parts.all) if (!part.field) part.display?.(record);
        for (const button of form.querySelectorAll("[data-save]")) button.hidden = !(record.key ? record.capabilities.update : record.capabilities.create);
        for (const button of form.querySelectorAll("[data-delete]")) button.hidden = !record.key || !record.capabilities.delete;
        for (const link of form.querySelectorAll("[data-print]")) {
            link.hidden = !record.key;
            if (record.key) {
                const url = new URL(link.dataset.printUrl, location.origin);
                url.search = form.dataset.panelQuery ?? location.search;
                url.searchParams.set(link.dataset.printKeyParameter || "id", record.key);
                link.href = url.toString();
            }
        }
        applyRules(record);
        syncToday();
        body.disabled = false;
    }
    async function load() {
        message.textContent = t("loading");
        try {
            state = await request(requestUrl());
            if (!form.isConnected) return;
            display(state.record); message.textContent = "";
            // Blocks that follow the record, such as Attachments, learn which record is shown.
            form.dispatchEvent(new CustomEvent("app-form:loaded", { bubbles: true, detail: { record: state.record, definitionVersion: state.definitionVersion } }));
            // After the defaults and whatever the loaded event's listeners filled in, so only the visitor's own changes count.
            snapshot(state.record);
        } catch (error) {
            const status = error instanceof ApiError ? error.status : 0;
            // The page normally knows this already; a class can still change its mind between rendering and this load.
            if (signInNeeded(error, anonymous)) { form.replaceWith(signInNotice(t("signInForm"))); return; }
            // Nobody asked for this, so focus stays where the visitor left it.
            showErrors({ "": [t(status === 403 ? "formForbidden" : status === 404 ? "recordNotFound" : "formLoadFailed")] }, { focus: false }); message.textContent = "";
        }
    }
    async function submit(remove = false) {
        if (!state || busy) return;
        const attachments = attachmentsFor(form);
        // A save waits for every queued file to be uploaded or removed. A deletion waits only for operations under way: the
        // files still queued would have belonged to the record it deletes.
        const files = attachments.map(block => block.standing());
        if (files.includes("working")) { window.alert(t("filesWorking")); return; }
        if (!remove && files.includes("queued")) { window.alert(t("filesBeforeSave")); return; }
        // The fields' own checks, including a field rule's Validate message, go through the same summary as the server's,
        // all at once, rather than the browser's bubble for the first that fails.
        if (!remove) {
            const failed = clientErrors(fields, controlOf, [...form.elements], unchangedBlank);
            if (Object.keys(failed).length) { showErrors(failed); return; }
        }
        if (remove && !window.confirm(t("confirmDelete"))) return;
        const values = {};
        if (!remove) for (const field of fields.filter(input => !input.disabled && input.dataset.readonly !== "true")) {
            let value = field.type === "checkbox" ? field.checked : field.value;
            // A hidden field is submitted like any other; one bound to a checkbox sends true or false, as a checkbox would.
            if (field.type === "hidden" && field.dataset.kind === "checkbox") value = value === "" ? null : truthy(value);
            // Preserve decimal precision; the resource binds this invariant string to decimal.
            else if (field.type === "number") value = value === "" ? null : value;
            else if (field.type === "datetime-local") {
                const original = dateTimes.get(field);
                value = value === original.shown ? original.value : fromLocalInput(value);
            }
            else if (value === "" && !["shuttle", "csv"].includes(field.dataset.kind)) value = null;
            values[field.dataset.field] = unchangedBlank(field) ? state.record.values[field.dataset.field] : value;
        }
        // The pending rows of the form's tabular blocks go with the record, so the server saves them together.
        const details = [];
        if (!remove) for (const detail of detailsFor(form)) {
            const pending = detail.pending();
            // A row's own check failed, and the block has shown which.
            if (pending === false) return;
            if (pending) details.push(pending);
        }
        busy = true;
        if (panel) form.setAttribute("aria-busy", "true");
        for (const block of attachments) block.saving(true);
        // Deleting needs no check. A service that shows no widget hands over its token only now.
        if (!remove) {
            const problem = await parts.prepare();
            if (problem) { showErrors({ "": [problem] }); busy = false; form.removeAttribute("aria-busy"); for (const block of attachments) block.saving(false); return; }
        }
        // Read before the form is disabled below, which would take every control with it.
        const formData = otherControls(form);
        const creating = !remove && !state.record.key;
        if (creating) {
            // A resource adopting uploads can check for files that expired while the draft was open.
            // Groups of 500 keep even 64-bit IDs within the form-data value limit.
            const ids = attachments.flatMap(block => block.listedIds?.() ?? []);
            for (let start = 0; start < ids.length; start += 500)
                formData["listedFileIds" + start] = ids.slice(start, start + 500).join(",");
        }
        body.disabled = true; showErrors(null); message.textContent = t(remove ? "deleting" : "saving");
        try {
            let result;
            try {
                result = await request(requestUrl(state.record.key), {
                    method: remove ? "DELETE" : state.record.key ? "PUT" : "POST",
                    headers: { RequestVerificationToken: state.antiforgeryToken },
                    body: { values, definitionVersion: state.definitionVersion, checksum: state.record.checksum, submissionKey, formData, ...(details.length ? { details } : {}) },
                });
            } catch (error) {
                if (!(error instanceof ApiError)) throw error;
                // Someone anonymous refused, or a session that ended, needs to sign in; what they entered stays in the form.
                if (signInNeeded(error, anonymous)) { message.replaceChildren(signInNotice(t("signInForm"))); return; }
                refusal(error); return;
            }
            // No record in the answer, whether it has no content or a body without one: the record is gone, or a public
            // form keeps nothing to come back to, so the visitor goes back.
            if (!result?.record) {
                if (panel) panel.saved(); else { snapshot(null); location.assign(returnTo ?? form.dataset.return); }
                return;
            }
            keep(result.record); message.textContent = t("saved");
            // Blocks that saved with the record take their rows from the answer; the others reload.
            const followUp = [];
            form.dispatchEvent(new CustomEvent("app-form:saved", { bubbles: true, detail: {
                record: result.record, definitionVersion: state.definitionVersion, details: result.details ?? [],
                waitUntil: task => followUp.push(task),
            } }));
            // Pending uploads must join a newly created record before the panel closes or a post-create redirect leaves the page.
            const followUpOk = (await Promise.all(followUp)).every(ok => ok !== false);
            if (panel && followUpOk) panel.saved();
            else if (!panel && creating && result.record.key && form.dataset.returnWithKey === "true" && form.dataset.return && followUpOk) {
                const destination = new URL(form.dataset.return, location.origin);
                destination.searchParams.set(form.dataset.keyParameter || "id", result.record.key);
                snapshot(null); location.assign(destination.toString());
            }
            // Rows and files that joined the record with the follow-ups are saved now too.
            release();
        } catch { showErrors({ "": [t("requestFailedRetained")] }); message.textContent = ""; }
        finally {
            busy = false; form.removeAttribute("aria-busy"); body.disabled = false;
            for (const block of attachments) block.saving(false);
            // Whatever the answer was, the server has seen this token and it will not work again.
            if (!remove) parts.reset();
        }
    }
    // A refused save. Some refusals have no body, such as an expired antiforgery token.
    function refusal(error) {
        const { status, problem: result } = error;
        message.textContent = "";
        // A block's rows were refused: the block marks the row, and every value stays. When the record could not share their
        // transaction it was saved before them, so the form now shows it and its next save is an update.
        if (result.block) {
            if (result.record) keep(result.record);
            for (const detail of detailsFor(form)) {
                if (result.record?.key) detail.keyed(result.record);
                // A block saved before the one that failed shows its rows as saved, so they are not sent again.
                const list = result.details?.find(saved => saved.block === detail.block)?.list;
                if (list) detail.saved(list);
                if (detail.block === result.block) detail.refused(result);
            }
            showErrors({ "": [t(result.record ? "rowsRefusedRecordSaved" : "rowsRefusedNothingSaved")] });
            return;
        }
        // These statuses have words of their own; anything else shows the server's own, such as a problem's detail.
        showErrors(result.errors ?? { "": [status === 403 ? t("operationForbidden") : status === 413 ? t("tooLarge") : status === 429 ? t("tooManyRequests") : errorText(error, t("operationFailed"))] });
    }
    // A saved record: shown, a new key for the next submission, and its key on the address.
    function keep(record) {
        display(record); submissionKey = newSubmissionKey(); snapshot(record);
        panel?.changed();
        // A public form may keep nothing to come back to, so a record with no key leaves the address alone.
        if (record.key) {
            const url = new URL(location.href);
            url.search = form.dataset.panelQuery ?? url.search;
            url.searchParams.set(form.dataset.keyParameter, record.key);
            if (panel) form.dataset.panelQuery = url.search;
            else history.replaceState(null, "", url);
        }
    }
    // Copy buttons appear where the browser offers a clipboard, which it does only on HTTPS pages and on localhost.
    const fieldNamed = name => fields.find(field => field.dataset.field === name);
    for (const button of form.querySelectorAll("[data-copy-field]")) {
        if (!navigator.clipboard?.writeText) continue;
        button.hidden = false;
        button.addEventListener("click", async () => {
            const field = fieldNamed(button.dataset.copyField);
            const text = field ? copyText(field) : "";
            // An empty field leaves the clipboard as it is.
            if (!text) return;
            // Cleared first, so a second copy is announced again.
            message.textContent = "";
            try { await navigator.clipboard.writeText(text); message.textContent = t("copied"); }
            catch { message.textContent = t("copyFailed"); }
        });
    }
    // A Today button fills in today's date as the visitor would type it, so field rules run and the form counts the change.
    for (const button of form.querySelectorAll("[data-today-for]")) button.addEventListener("click", () => {
        const field = fieldNamed(button.dataset.todayFor);
        if (!field || field.disabled || field.readOnly) return;
        field.value = todayText();
        field.dispatchEvent(new Event("input", { bubbles: true }));
        field.dispatchEvent(new Event("change", { bubbles: true }));
    });
    // Only an editable field has one: a record, a Read Only condition or a field rule that locks the field hides it.
    function syncToday() {
        for (const button of form.querySelectorAll("[data-today-for]")) {
            const field = fieldNamed(button.dataset.todayFor);
            button.hidden = !field || field.disabled || field.readOnly;
        }
    }
    // Leaving or reloading the page with changes not yet saved asks first, unless the form's block opts out. The values the form
    // would send are compared with those it loaded or last saved, so a value set back, or one a control set in code, counts as
    // it stands. The listener is there only once something has changed, so an untouched page stays in the browser's page cache.
    const warns = form.dataset.unsavedWarning !== "off";
    let baseline = null, guarding = false;
    const fieldValues = () => JSON.stringify(fields.map(field => [field.dataset.field, field.type === "checkbox" ? field.checked : field.value]));
    // Whether anything differs from the snapshot, whatever the form is doing; unsaved() also asks whether leaving now would lose it.
    // A view-only parent can still have a conversation that saves independently.
    const pending = () => detailsFor(form).some(detail => detail.changed?.())
        || (baseline !== null && (fieldValues() !== baseline || attachmentsFor(form).some(block => block.unsaved?.())));
    const unsaved = () => !busy && form.isConnected && form.closest("dialog")?.open !== false && pending();
    function guard(event) {
        if (!unsaved()) return;
        event.preventDefault();
        event.returnValue = "";
    }
    // The listener goes once nothing is left unsaved. A record saved without its rows, or before its files joined it, keeps it.
    function release() {
        if (guarding && !pending()) { window.removeEventListener("beforeunload", guard); guarding = false; }
    }
    // Taken whether or not the form warns, so a refresh can tell whether the visitor has edits to keep.
    function snapshot(record) {
        baseline = record && (record.key ? record.capabilities.update : record.capabilities.create) ? fieldValues() : null;
        release();
    }
    function edited() {
        syncToday();
        if (!warns || guarding || (baseline === null && !pending())) return;
        window.addEventListener("beforeunload", guard);
        guarding = true;
    }
    form.addEventListener("input", edited);
    form.addEventListener("change", edited);
    form.addEventListener("app-tabular:saved", release);
    form.addEventListener("submit", event => {
        event.preventDefault();
        submit().finally(() => form.dispatchEvent(new CustomEvent("app-form:submit-ended")));
    });
    form.querySelectorAll("[data-delete]").forEach(button => button.addEventListener("click", () => submit(true)));
    // Another script changed the record behind the form, such as a block that saves part of it through its own endpoint, and says
    // so with an app-form:refresh event on the document. A form showing a saved record with no unsaved edits reads it again; one
    // with edits is left alone and catches up at its next save.
    const refresh = () => { if (state?.record?.key && !busy && !pending()) load(); };
    document.addEventListener("app-form:refresh", refresh);
    load();
    return () => {
        document.removeEventListener("app-form:refresh", refresh);
        window.removeEventListener("beforeunload", guard); guarding = false;
        parts.dispose();
    };
}

// Ctrl+S, or Cmd+S on a Mac, saves the form being edited: the one holding focus, or else the first one displayed, so a closed
// sidebar is skipped. Focus moves to its Save button first, as a click would move it, so a control that commits what was typed
// when it loses focus, such as a searchable select with free text, has done so. A form with no Save button to show, such as a
// view-only one, leaves the browser's own shortcut alone; one whose save is under way keeps it from opening the Save dialog.
// addEventListener registers this same function only once per document.
function saveOnShortcut(event) {
    if (event.defaultPrevented || !(event.ctrlKey || event.metaKey) || event.altKey || event.shiftKey || event.key?.toLowerCase() !== "s") return;
    const form = document.activeElement?.closest?.("form[data-app-form]")
        ?? [...document.querySelectorAll("form[data-app-form]")].find(candidate => candidate.getClientRects().length > 0);
    const save = form?.querySelector("[data-save]:not([hidden])");
    if (!save) return;
    event.preventDefault();
    if (save.matches(":disabled")) return;
    save.focus();
    form.requestSubmit(save);
}
// Opening an Attachments block's Upload dialog fetches the locally packaged Uppy modules and stylesheet once.
