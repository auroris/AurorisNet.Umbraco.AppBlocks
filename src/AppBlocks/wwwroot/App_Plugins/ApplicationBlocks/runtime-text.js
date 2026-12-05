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
    yes: "Yes",
    no: "No",
    currentValue: "{value} (current value)",
    noMatchingChoices: "No matching choices",
    useTypedChoice: "Use “{value}”",
    enterOrSelect: "Enter or select a value.",
    removeChoice: "Remove selection",
    chooseAvailable: "Select an available choice.",
    requestFailed: "The request could not be completed.",
    requestFailedRetained: "The request could not be completed. Your entered values have been retained.",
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
    tooLarge: "This is too much to send at once. Shorten what you entered and try again.",
    tooManyRequests: "That was too many tries. Wait a minute and try again.",
    operationFailed: "The operation failed. Reload the page if the record has changed.",
    sizeBytes: "{size} B",
    sizeKilobytes: "{size} KB",
    sizeMegabytes: "{size} MB",
    noRows: "No rows yet.",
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
    rowConflict: "This row was changed elsewhere. Reload the rows to see it; the changes entered here would then be lost.",
    rowsSaveFailed: "The rows could not be saved.",
    rowsSaveFailedReload: "The rows could not be saved. Reload the page and try again.",
    nothingToSave: "Nothing to save.",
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
export const dateTimeText = value => new Date(value).toLocaleString(locale);
export const numberText = (value, digits = 0) => value.toLocaleString(locale, { minimumFractionDigits: digits, maximumFractionDigits: digits });
export const sizeText = bytes => bytes < 1024 ? t("sizeBytes", { size: numberText(bytes) })
    : bytes < 1048576 ? t("sizeKilobytes", { size: numberText(Math.round(bytes / 1024)) }) : t("sizeMegabytes", { size: numberText(bytes / 1048576, 1) });

