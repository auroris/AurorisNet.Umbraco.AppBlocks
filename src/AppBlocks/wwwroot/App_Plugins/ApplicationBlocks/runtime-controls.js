import { ApiError, pathBase } from "./data-api.js";
import { t, limitText, siteTimeZone, instantAt, wallTimeText } from "./runtime-text.js";

// Nothing to show, so a new record's default may fill it.
export const blank = value => value === undefined || value === null || value === "";
// Defaults and hidden fields hold their values as text, so a checkbox's arrives as "true" or "false".
export const truthy = value => value === true || typeof value === "string" && /^(true|1|yes|on)$/i.test(value.trim());
// A key for one submission, so a retry is not saved twice. crypto.randomUUID exists only on HTTPS and localhost, and a public
// site may be plain HTTP; getRandomValues exists everywhere and is just as random. Both give a version 4 UUID, which the server parses.
export function newSubmissionKey() {
    if (crypto.randomUUID) return crypto.randomUUID();
    const bytes = crypto.getRandomValues(new Uint8Array(16));
    bytes[6] = bytes[6] & 0x0f | 0x40; bytes[8] = bytes[8] & 0x3f | 0x80;
    const hex = Array.from(bytes, byte => byte.toString(16).padStart(2, "0")).join("");
    return `${hex.slice(0, 8)}-${hex.slice(8, 12)}-${hex.slice(12, 16)}-${hex.slice(16, 20)}-${hex.slice(20)}`;
}
// What an anonymous visitor sees when a block's class or engine refuses them, in place of an error.
export function signInNotice(text) {
    const notice = document.createElement("p");
    notice.className = "app-block-signin"; notice.setAttribute("role", "status"); notice.textContent = text;
    return notice;
}
// Shows an error summary, which is always an alert, so a screen reader reads it once as it appears. The summary itself never
// takes focus, which would read it a second time. After the visitor's own action, focus may go to the first control in
// error (target), as the browser's own check does; a summary nobody asked for, such as a failed first load, moves nothing.
export function revealSummary(summary, target = null) {
    summary.setAttribute("role", "alert");
    summary.hidden = false;
    if (target && typeof target.focus === "function") target.focus();
}
// What a control of each type asks for when its text is not yet a value of that type, such as half a date, and when it is one
// of another type, such as an email address without an @.
const incompleteTexts = { number: "fieldNumber", range: "fieldNumber", date: "fieldDate", time: "fieldTime", "datetime-local": "fieldDateTime" };
const mismatchTexts = { email: "fieldEmail", url: "fieldUrl" };
// Why a control fails its own check, in the page's language. The browser's validationMessage is in the language of the browser's
// interface, which need not be the page's, so it is used only for a message the page set with setCustomValidity.
export function validityText(control) {
    const { validity, type, min, max } = control;
    if (!validity || validity.customError) return control.validationMessage;
    const invalid = t("fieldInvalid");
    // A half-typed date in a required control is both incomplete and missing; what is there only needs finishing.
    if (validity.badInput) return incompleteTexts[type] ? t(incompleteTexts[type]) : invalid;
    if (validity.valueMissing) return t("fieldRequired");
    if (validity.typeMismatch) return mismatchTexts[type] ? t(mismatchTexts[type]) : invalid;
    // The pattern's author says what it means in the title, as the browser's own message quotes it.
    if (validity.patternMismatch) return control.title || invalid;
    if (validity.tooLong) return t("fieldLength", { 0: limitText(control.maxLength) });
    if (validity.tooShort) return t("fieldMinLength", { count: limitText(control.minLength) });
    if ((validity.rangeUnderflow || validity.rangeOverflow) && (type === "number" || type === "range"))
        return min !== "" && max !== "" ? t("fieldRangeBetween", { minimum: limitText(min), maximum: limitText(max) })
            : validity.rangeUnderflow ? t("fieldMinimum", { minimum: limitText(min) }) : t("fieldMaximum", { maximum: limitText(max) });
    // Without a step of its own, a control that holds a time takes whole minutes.
    if (validity.stepMismatch && !control.step && (type === "time" || type === "datetime-local")) return t("fieldWholeMinutes");
    return invalid;
}
// Hides or shows a block or a field's cell. A block a Visibility condition hides is drawn with the hidden attribute and the
// app-block-invisible class; older markup used an inline display: none. Showing undoes all three, hiding sets the first two.
export function setBlockHidden(element, hidden) {
    element.hidden = hidden;
    element.classList.toggle("app-block-invisible", hidden);
    if (!hidden && element.style?.display === "none") element.style.display = "";
}
// Whether the server drew a block, or a block around it, hidden by its Visibility condition, in either markup. Ask before
// any script has hidden it, since setBlockHidden leaves the same marks.
export const drawnHidden = element => !!element.closest('.app-block-invisible, [style*="display: none"], [style*="display:none"]');
// Whether a refusal asks the caller to sign in: a 401 always, since it says nobody is signed in or a session has ended,
// and a 403 when the page was drawn for someone anonymous, since a signed-in caller refused needs more than signing in.
export const signInNeeded = (error, anonymous) => error instanceof ApiError && (error.status === 401 || error.status === 403 && anonymous);
// What a refused batch of rows says: every message among its errors, or else its detail or title, or else the fallback.
// A refusal of the whole batch, such as a field the data source does not have, carries only errors.
export function problemLines(problem, fallback) {
    const lines = Object.values(problem.errors ?? {}).flat().filter(line => typeof line === "string" && line);
    return lines.length ? lines : [problem.detail || problem.title || fallback];
}
// A block's endpoint below the address the server gave it, such as a record's key, with the page's own query so the
// endpoint sees the parameters the page did, the endpoint's own query values over those, and the given values last.
export function endpointUrl(api, segments = [], query = {}, search = location.search) {
    const url = new URL(api, location.origin);
    for (const segment of segments) url.pathname += `/${encodeURIComponent(segment)}`;
    const internalQuery = new URLSearchParams(url.search);
    url.search = search;
    for (const [name, value] of internalQuery) url.searchParams.set(name, value);
    for (const [name, value] of Object.entries(query)) url.searchParams.set(name, value);
    return url;
}
// One of a block's own buttons. It carries form="" so the enclosing form neither submits on it nor counts it among its controls.
export function actionButton(label, onClick) {
    const button = document.createElement("button");
    button.type = "button"; button.setAttribute("form", ""); button.textContent = label;
    button.addEventListener("click", onClick);
    return button;
}
// A datetime-local control holds wall-clock time with no zone, and the server sends and takes ISO date-times. The wall clock is the
// site's time zone when the site sets one, and otherwise the browser's.
export function toLocalInput(value) {
    const date = new Date(value);
    if (siteTimeZone) return wallTimeText(date.getTime(), siteTimeZone);
    return new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 16);
}
export function fromLocalInput(text) {
    if (text === "") return null;
    const wall = siteTimeZone && /^(\d{4})-(\d{2})-(\d{2})T(\d{2}):(\d{2})(?::(\d{2}))?/.exec(text);
    if (!wall) return new Date(text).toISOString();
    const [, year, month, date, hour, minute, second] = wall.map(Number);
    return new Date(instantAt(Date.UTC(year, month - 1, date, hour, minute, second || 0), siteTimeZone)).toISOString();
}
// A value as text, for a link's text and its address: nothing for no value, true or false for a checkbox.
export const plain = value => blank(value) ? "" : String(value).trim();
// A record's own value of that name, so a template naming {constructor} reads a field or nothing.
export const valueOf = (values, name) => Object.hasOwn(values, name) ? values[name] : null;
// An address a page may link to: a path, or an http, https, mailto or tel address. Another scheme, such as javascript:, and
// an address that starts with two slashes, which leaves the site as a full address would, give null. AppBlockField.IsSafeLink
// is the same rule, which publishing applies to the template.
export function safeAddress(link) {
    if (!link || /[\u0000-\u001f\u007f-\u009f]/.test(link) || /^[/\\]{2}/.test(link)) return null;
    const scheme = /^([a-z][a-z0-9+.-]*):/i.exec(link);
    return !scheme || /^(https?|mailto|tel)$/i.test(scheme[1]) ? link : null;
}
// The address a Display value links to, from its template and the record shown: {field} becomes that field's value, escaped
// so that it stays the one part of the address it was written into. A template that is one field alone takes the whole
// address from it, for a field that holds an address. A path from the site's root gets the site's path base.
export function recordAddress(template, values) {
    const text = (template ?? "").trim();
    const whole = /^\{([^{}]*)\}$/.exec(text);
    // A mail or phone address has no host for a value to change, and mail and dialling programs differ on whether they read
    // %40 and %2B back, so there an @ and a + stay as written.
    const literal = /^(mailto|tel):/i.test(text);
    const escaped = value => literal ? encodeURIComponent(value).replace(/%40/g, "@").replace(/%2B/gi, "+") : encodeURIComponent(value);
    const link = safeAddress(whole ? plain(valueOf(values, whole[1].trim())) : text.replace(/\{([^{}]*)\}/g, (_, name) => escaped(plain(valueOf(values, name.trim())))));
    return link?.startsWith("/") ? pathBase + link : link;
}
// A templated mailto: address from an Email link block: fills {field} placeholders from the record (and live edits),
// omits body lines whose placeholders are all empty, strips line breaks from headers, and deduplicates recipients.
export function buildMailto(templates, values) {
    const token = /\{([^{}]*)\}/g;
    const textOf = value => typeof value === "boolean" ? (value ? t("yes") : t("no")) : plain(value);
    const inline = template => (template ?? "").replace(token, (_, name) => textOf(valueOf(values, name.trim()))).replace(/[\r\n]+/g, " ").trim();
    const addresses = (raw, seen) => {
        const list = [];
        for (const part of raw.split(/[,;]+/)) {
            const address = part.replace(/[\r\n]+/g, "").trim();
            if (!address) continue;
            const key = address.toLowerCase();
            if (seen.has(key)) continue;
            seen.add(key);
            list.push(address);
        }
        return list;
    };
    const seen = new Set();
    const to = addresses(inline(templates.to), seen);
    if (!to.length) return { href: null, text: inline(templates.emptyText) };
    const cc = addresses(inline(templates.cc), seen);
    const bcc = addresses(inline(templates.bcc), seen);
    const subject = inline(templates.subject);
    const bodyLines = [];
    for (const line of (templates.body ?? "").replace(/\r\n?/g, "\n").split("\n")) {
        const matches = [...line.matchAll(token)];
        if (matches.length && matches.every(match => !textOf(valueOf(values, match[1].trim())))) continue;
        bodyLines.push(line.replace(token, (_, name) => textOf(valueOf(values, name.trim()))).trimEnd());
    }
    const collapsed = [];
    for (const line of bodyLines) {
        const empty = !line.trim();
        if (empty && (!collapsed.length || collapsed.at(-1) === "")) continue;
        collapsed.push(empty ? "" : line);
    }
    while (collapsed.length && collapsed.at(-1) === "") collapsed.pop();
    const body = collapsed.join("\r\n");
    const encodeRecipient = value => encodeURIComponent(value).replace(/%40/gi, "@").replace(/%2B/gi, "+");
    const params = [];
    if (cc.length) params.push("cc=" + cc.map(encodeRecipient).join(","));
    if (bcc.length) params.push("bcc=" + bcc.map(encodeRecipient).join(","));
    if (subject) params.push("subject=" + encodeURIComponent(subject));
    if (body) params.push("body=" + encodeURIComponent(body));
    const href = "mailto:" + to.map(encodeRecipient).join(",") + (params.length ? "?" + params.join("&") : "");
    return { href, text: inline(templates.linkText) || to.join(", ") };
}
// A stored value no longer among the choices stays visible and selected as it is, so saving another field leaves it alone.
export function retiredOption(choices, value) {
    if (blank(value) || [...choices].some(choice => choice.value === String(value))) return null;
    return new Option(t("currentValue", { value }), String(value));
}
// The form's other named controls, such as a captcha widget's hidden token or a honeypot: everything the browser would
// have submitted except its fields, passwords, files and the antiforgery field, which travels in a header. Sent apart from
// the fields, so the server's validation and strict binding never see them. A repeated name goes as a list, which the
// server leaves out rather than guess at. A block's own controls carry form="", so they are not among the form's elements.
export function otherControls(form) {
    const controls = {};
    const add = (name, value) => { controls[name] = Object.hasOwn(controls, name) ? [controls[name], value].flat() : value; };
    for (const control of form.elements) {
        if (!control.name || !["INPUT", "SELECT", "TEXTAREA"].includes(control.tagName)) continue;
        if (control.matches("[data-field], :disabled") || control.name === "__RequestVerificationToken") continue;
        if (["password", "file", "submit", "button", "reset", "image"].includes(control.type)) continue;
        if (["checkbox", "radio"].includes(control.type) && !control.checked) continue;
        if (control.type === "select-multiple") for (const option of control.selectedOptions) add(control.name, option.value);
        else add(control.name, control.value);
    }
    return controls;
}
