// Keep each entry on one line with four spaces of indentation, a double-quoted default and a trailing comma.
// LocalisationTests reads this layout to check the shipped translations.
// Every text the runtime shows, by id, in English. A site that translates or rewords them writes a JSON object of the ids
// it changes into <script type="application/json" data-appblocks-strings>, read once here; an id it leaves out, or a value
// that is not text, keeps the English. {name} stands for a value filled in when the text is shown.
const strings = {
    cancel: "Cancel",
    loading: "Loading…",
    saving: "Saving…",
    deleting: "Deleting…",
    saved: "Saved.",
    copied: "Copied.",
    copyFailed: "The value could not be copied.",
    yes: "Yes",
    no: "No",
    currentValue: "{value} (current value)",
    noMatchingChoices: "No matching choices",
    useTypedChoice: "Use “{value}”",
    enterOrSelect: "Enter or select a value.",
    removeChoice: "Remove selection",
    chooseAvailable: "Select an available choice.",
    requestFailed: "The request could not be completed.",
    requestFailedRetained: "The request could not be completed. Your entries are still here.",
    signInForm: "Sign in to use this form.",
    signInRows: "Sign in to see the rows.",
    signInThenRetry: "Sign in, then try again.",
    shuttleOneLine: "The selected values must be one line of CSV.",
    shuttleInvalid: "The selected CSV is invalid.",
    shuttleUnique: "Selected values must be unique and non-empty.",
    shuttleRequired: "Select at least one item.",
    shuttleSelected: "{count} selected.",
    shuttleOrder: "{count} selected. Order: {order}.",
    shuttleOrderNone: "none",
    formForbidden: "You do not have access to this form.",
    recordNotFound: "The record was not found.",
    formLoadFailed: "The form could not be loaded.",
    confirmDelete: "Delete this record?",
    rowsRefusedRecordSaved: "The record was saved, but its rows were not. Correct the rows marked below and save again.",
    rowsRefusedNothingSaved: "Nothing was saved. Correct the rows marked below and save again.",
    operationForbidden: "This operation is not permitted.",
    tooLarge: "Your submission is too large. Shorten your entries and try again.",
    tooManyRequests: "Too many attempts. Wait a minute and try again.",
    operationFailed: "The operation failed. Reload the page if the record has changed.",
    sizeBytes: "{size} B",
    sizeKilobytes: "{size} KB",
    sizeMegabytes: "{size} MB",
    noRows: "No rows yet.",
    earlierRows: "Load earlier entries",
    deleteRow: "Delete",
    undoDelete: "Undo",
    deleteRowNumber: "Delete row {number}",
    undoDeleteRowNumber: "Undo deleting row {number}",
    rowMarkedDeleted: "Row {number} will be deleted when you save.",
    cellInRow: "{column}, row {number}",
    saveRecordBeforeRows: "Save the record before adding rows.",
    reloadRows: "Reload rows",
    rowsLoadFailed: "The rows could not be loaded.",
    rowNumber: "Row {number}",
    rowConflict: "This row was changed elsewhere. Reload the rows to see the latest version; unsaved edits here will be lost.",
    rowsSaveFailed: "The rows could not be saved.",
    rowsSaveFailedReload: "The rows could not be saved. Reload the page and try again.",
    nothingToSave: "Nothing to save.",
    fieldRequired: "A value is required.",
    fieldInvalid: "Enter a valid value.",
    fieldLength: "Use at most {0} characters.",
    fieldMinLength: "Use at least {count} characters.",
    fieldRangeBetween: "Enter a number from {minimum} to {maximum}.",
    fieldMinimum: "Enter {minimum} or more.",
    fieldMaximum: "Enter {maximum} or less.",
    fieldNumber: "Enter a number.",
    fieldDate: "Enter a complete date.",
    fieldTime: "Enter a complete time.",
    fieldDateTime: "Enter a complete date and time.",
    fieldWholeMinutes: "Enter a time in whole minutes, without seconds.",
    fieldEmail: "Enter an email address, such as name@example.com.",
    fieldUrl: "Enter a web address, such as https://example.com.",
};
export function addStrings(defaults) { Object.assign(strings, defaults); }

// A picker popup takes its interface language from the page that opened it.
export function textForPage(page) {
    let overrides;
    try { overrides = JSON.parse(page?.querySelector("script[data-appblocks-strings]")?.textContent || "{}"); }
    catch { /* Use the shipped English if the page's overrides are invalid. */ }
    // An id no module declared, such as one from a newer companion module than the runtime, shows as itself rather than throw.
    return (id, values = {}) => {
        const text = typeof overrides?.[id] === "string" ? overrides[id] : typeof strings[id] === "string" ? strings[id] : String(id);
        return text.replace(/\{(\w+)\}/g, (match, name) => Object.hasOwn(values, name) ? String(values[name]) : match);
    };
}
export const t = textForPage(globalThis.document);
// Dates, times and sizes follow the page's language, as the server's own text does, or the browser's when the page names
// none or one the browser does not know.
const locale = (() => { try { return Intl.getCanonicalLocales(document.documentElement.lang || [])[0]; } catch { return undefined; } })();
// The site's time zone, an IANA id from the appblocks-time-zone meta tag the server writes when one is set, or undefined: then the
// browser's own zone applies, as it always has. A zone this browser does not know is treated as none. The id is kept as the site
// wrote it, not the browser's canonical name for it (EST, not America/Panama), so the label beside a control matches the backoffice.
export const siteTimeZone = (() => {
    const zone = globalThis.document?.querySelector('meta[name="appblocks-time-zone"]')?.content.trim();
    try { return zone && new Intl.DateTimeFormat("en-US", { timeZone: zone }) ? zone : undefined; } catch { return undefined; }
})();
export const dateTimeText = value => new Date(value).toLocaleString(locale, siteTimeZone ? { timeZone: siteTimeZone } : undefined);

const day = 86400000;
const wallFormats = new Map();
// An instant's wall clock in a zone, as the milliseconds a UTC date of the same fields would have (seconds kept, milliseconds dropped).
function wallClock(instant, zone) {
    let format = wallFormats.get(zone);
    if (!format) wallFormats.set(zone, format = new Intl.DateTimeFormat("en-US", { timeZone: zone, hourCycle: "h23",
        year: "numeric", month: "2-digit", day: "2-digit", hour: "2-digit", minute: "2-digit", second: "2-digit" }));
    const part = Object.fromEntries(format.formatToParts(new Date(instant)).map(({ type, value }) => [type, Number(value)]));
    return Date.UTC(part.year, part.month - 1, part.day, part.hour, part.minute, part.second);
}
const offsetAt = (instant, zone) => wallClock(instant, zone) - (instant - ((instant % 1000) + 1000) % 1000);
/**
 * The instant at which a zone's clock shows a wall time, given as the milliseconds of a UTC date with the same fields. A time the
 * clocks skip moves forward by the length of the gap (02:17 in a one-hour spring gap is 03:17); a time they show twice is the
 * earlier instant. Both assume no more than one change within a day either side, which holds for every zone in use.
 */
export function instantAt(wallTime, zone) {
    const before = wallTime - offsetAt(wallTime - day, zone), after = wallTime - offsetAt(wallTime + day, zone);
    const valid = [before, after].filter(instant => instant + offsetAt(instant, zone) === wallTime);
    return valid.length ? Math.min(...valid) : before;
}
/** An instant's date and time on a zone's clock, as a datetime-local control holds it: yyyy-MM-ddTHH:mm. */
export const wallTimeText = (instant, zone) => new Date(wallClock(instant, zone)).toISOString().slice(0, 16);
/** Today's date on the site's clock, or the browser's when the site sets no zone, as a date control holds it: yyyy-MM-dd. */
export function todayText(now = Date.now()) {
    if (siteTimeZone) return wallTimeText(now, siteTimeZone).slice(0, 10);
    const date = new Date(now);
    return new Date(date.getTime() - date.getTimezoneOffset() * 60000).toISOString().slice(0, 10);
}
export const numberText = (value, digits = 0) => value.toLocaleString(locale, { minimumFractionDigits: digits, maximumFractionDigits: digits });
// A limit as its author wrote it, 0.25 or 5, with the page language's own separators.
export const limitText = limit => Number.isFinite(Number(limit)) ? Number(limit).toLocaleString(locale, { maximumFractionDigits: 20 }) : String(limit);
export const sizeText = bytes => bytes < 1024 ? t("sizeBytes", { size: numberText(bytes) })
    : bytes < 1048576 ? t("sizeKilobytes", { size: numberText(Math.round(bytes / 1024)) }) : t("sizeMegabytes", { size: numberText(bytes / 1048576, 1) });

