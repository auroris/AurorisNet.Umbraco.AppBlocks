import "./attachments-text.js";
import { ApiError, errorText, request } from "./data-api.js";
import { t, dateTimeText, numberText, sizeText } from "./runtime-text.js";
import { newSubmissionKey, signInNotice, signInNeeded, endpointUrl, actionButton, plain } from "./runtime-controls.js";
import { registerAttachments, submissionKeyFor, registerBlock } from "./form-coordination.js";

// The page's CSP nonce, from the script element that loaded this module or the runtime, for the stylesheet added below.
const withoutQuery = url => url.split(/[?#]/, 1)[0];
const ownScripts = [withoutQuery(import.meta.url), new URL("./runtime.js", import.meta.url).href];
const nonce = [...document.scripts].find(script => script.nonce && ownScripts.includes(withoutQuery(script.src)))?.nonce;

// Uppy and its stylesheet, loaded once on first use. A load that fails is forgotten, so the next attempt asks again; the module
// is asked for under a new address then, because a browser remembers a module that failed to load under its address.
let uppyAssets;
let uppyAttempts = 0;
// Numbers the questions the blocks ask, for their labels' ids.
let askCount = 0;
function loadUppy() {
    if (uppyAssets) return uppyAssets;
    const attempt = uppyAttempts++;
    let link = document.querySelector("link[data-attachments-uppy]");
    const loading = Promise.all([
        import(attempt ? `./uppy.js?attempt=${attempt}` : "./uppy.js"),
        link ? Promise.resolve() : new Promise((resolve, reject) => {
            link = document.createElement("link");
            link.rel = "stylesheet"; link.href = new URL("./uppy.css", import.meta.url).href;
            link.dataset.attachmentsUppy = "";
            if (nonce) link.nonce = nonce;
            link.onload = resolve;
            link.onerror = () => { link.remove(); reject(new Error("The uploader's stylesheet could not load.")); };
            document.head.append(link);
        }),
    ]).then(([module]) => module);
    uppyAssets = loading;
    loading.catch(() => { if (uppyAssets === loading) uppyAssets = null; });
    return loading;
}
// A record's files, served by the block's attachments endpoint. Inside a form the block follows the form's record through
// the app-form:loaded and app-form:saved events and asks with its key; on its own it asks at once with the page's
// address. Writes carry the antiforgery token the list handed out. A form's new record has no
// key yet. When the server allows it for this caller (data-new-uploads="allowed"), its files go up ahead under the form's
// submission key and join the record once the form has saved it; otherwise the block asks for the record to be saved first.
export function mountAttachments(root) {
    const api = root.dataset.api;
    const form = root.dataset.owner === "form" ? root.closest("[data-app-form]") : null;
    const keyParameter = root.dataset.keyParameter || "id";
    const readOnly = root.dataset.readOnly === "true";
    const anonymous = root.dataset.anonymous === "true";
    const newUploads = !readOnly && root.dataset.newUploads === "allowed";
    const maxSize = Number(root.dataset.maxSize) || 0;
    const list = root.querySelector(".app-attachments-list");
    const message = root.querySelector(".app-attachments-message");
    const errors = root.querySelector(".app-attachments-errors");
    const upload = root.querySelector(".app-attachments-upload");
    const retryButton = upload?.querySelector("[data-attachment-retry]");
    const addButton = root.querySelector("[data-attachment-add]");
    const addLabel = addButton?.querySelector("[data-attachment-add-label]");
    const addText = addLabel?.textContent;
    const progressCircle = addButton?.querySelector(".app-attachments-progress");
    const dialog = root.querySelector(".app-attachments-dialog");
    const uploadErrors = root.querySelector(".app-attachments-upload-errors");
    let recordKey = null;
    // The submission key a new record's files went up under, and whether any did, until they join the saved record.
    let pendingKey = null;
    let pendingFiles = false;
    let state = null;
    let busy = false;
    let saving = false;
    let uploader = null;
    let uploaderReady = null;
    let loadFailed = false;
    // The control to give focus back to once the list is drawn again: the file's id and which of its actions, and what to say
    // instead when the file is no longer listed.
    let focusAfter = null;
    let uploading = 0;
    // The list read again after uploads, and whether uploads that finished meanwhile need it read once more.
    let refreshing = false;
    let refreshAgain = false;
    // The file the upload notice is about, if any, and whether the block's notice is showing it.
    let problemFileId = null;
    let uploadNotice = false;
    // The current batch's successes, announced once its files are listed.
    const uploaded = [];
    // The purpose, label and notes copied onto each file when it is added.
    const details = () => upload?.querySelectorAll("[data-attachment-purpose], [data-attachment-label], [data-attachment-notes]") ?? [];
    const unfinished = () => uploader?.getFiles().some(file => !file.progress.uploadComplete) ?? false;
    const transferring = () => uploading > 0;
    const failedFile = () => uploader?.getFiles().find(file => file.error);
    function syncUploadButton() {
        const working = transferring();
        const failed = !!failedFile();
        const progress = uploader?.getState().totalProgress ?? 0;
        if (addLabel) addLabel.textContent = working ? t("uploadProgress", { progress: numberText(progress) }) : failed ? t("uploaderUploadFailed") : addText;
        if (progressCircle) {
            progressCircle.hidden = !working && !failed;
            progressCircle.dataset.state = working ? "uploading" : "failed";
            progressCircle.style.setProperty("--upload-progress", `${progress}%`);
            progressCircle.textContent = !working && failed ? "!" : "";
        }
        if (retryButton) {
            retryButton.hidden = !failed;
            retryButton.disabled = saving || busy || working;
        }
    }
    // While the block or its form is working, the list says it is busy and its actions refuse, but nothing is made inert or
    // disabled that may hold focus: a file's Rename or Remove keeps focus while its request runs, and the list's links stay
    // usable. Only the Upload button, which nobody is on meanwhile, is disabled. Reading the list after uploads does not lock
    // the upload dialog: someone may be typing the details for their next files, and those files may go up meanwhile.
    function syncBusy() {
        const locked = saving || busy;
        const working = locked || refreshing || transferring();
        list.setAttribute("aria-busy", String(locked || refreshing));
        if (dialog) dialog.inert = locked;
        if (addButton) addButton.disabled = locked;
        uploader?.getPlugin("Dashboard").setOptions({ disabled: locked });
        syncUploadButton();
        for (const button of list.querySelectorAll("button")) button.setAttribute("aria-disabled", String(working));
    }
    // Whether the files shown are a new record's, sent ahead of its save.
    const pending = () => !!form && !recordKey && newUploads;
    const search = () => root.closest("[data-app-form]")?.dataset.panelQuery;
    const requestUrl = (id = null) => {
        const below = id === null ? [] : [id];
        if (pending()) return endpointUrl(api, ["new", pendingKey, ...below], {}, search());
        return endpointUrl(api, below, form && recordKey ? { [keyParameter]: recordKey } : {}, search());
    };
    // The block's notice, beside the list, says what last went wrong with anything the block did. The upload dialog's notice
    // says only what went wrong uploading, and which file it was about when it was about one; the block's notice repeats it
    // for a closed dialog. A rename's refusal therefore never greets the next person to open Upload.
    function fail(text) { uploadNotice = false; errors.textContent = text; errors.hidden = false; }
    function clear() { uploadNotice = false; errors.textContent = ""; errors.hidden = true; }
    function failUpload(text, fileId = null) {
        problemFileId = fileId;
        if (uploadErrors) { uploadErrors.textContent = text; uploadErrors.hidden = false; }
        fail(text); uploadNotice = true;
    }
    function clearUpload() {
        problemFileId = null;
        if (uploadErrors) { uploadErrors.textContent = ""; uploadErrors.hidden = true; }
        if (uploadNotice) clear();
    }
    addButton?.addEventListener("click", async () => {
        if (saving || busy) return;
        dialog.showModal();
        await prepareUploader();
    });
    root.querySelector("[data-attachment-close]")?.addEventListener("click", () => dialog.close());
    const resetDetails = () => { if (!dialog.open && !unfinished()) for (const field of details()) field.value = ""; };
    function dismissCompleted() {
        if (dialog.open) return;
        for (const file of uploader?.getFiles() ?? [])
            if (file.progress.uploadComplete && !file.error) uploader.removeFile(file.id);
        resetDetails();
    }
    dialog?.addEventListener("close", dismissCompleted);
    dialog?.addEventListener("cancel", event => { if (saving || busy) event.preventDefault(); });
    // Enter in upload metadata must not submit the enclosing record form.
    dialog?.addEventListener("keydown", event => { if (event.key === "Enter" && event.target.matches("input")) event.preventDefault(); });
    // Uppy's texts from the runtime's ids, so a site translates the uploader as it does every other text. Uppy fills in
    // %{name} itself; a text with a count has a singular id and a plural one.
    function uploaderStrings(limit) {
        const counted = (one, many, values) => ({ 0: t(one, values), 1: t(many, values) });
        return {
            dashboardTitle: t("uploaderTitle"),
            dropPasteFiles: t("uploaderDropOrBrowse", { browse: "%{browseFiles}" }),
            browseFiles: t("uploaderBrowse"),
            dropHint: t("uploaderDropHint"),
            addMore: t("uploaderAddMore"),
            addMoreFiles: t("uploaderAddMoreFiles"),
            addingMoreFiles: t("uploaderAddingMoreFiles"),
            back: t("uploaderBack"),
            xFilesSelected: counted("uploaderFileSelected", "uploaderFilesSelected", { count: "%{smart_count}" }),
            xMoreFilesAdded: counted("uploaderFileAdded", "uploaderFilesAdded", { count: "%{smart_count}" }),
            removeFile: t("uploaderRemoveFile"),
            cancel: t("uploaderCancel"),
            cancelUpload: t("uploaderCancelUpload"),
            uploading: t("uploading"),
            uploadingXFiles: counted("uploaderUploadingFile", "uploaderUploadingFiles", { count: "%{smart_count}" }),
            filesUploadedOfTotal: counted("uploaderFileProgress", "uploaderFilesProgress", { complete: "%{complete}", count: "%{smart_count}" }),
            dataUploadedOfTotal: t("uploaderDataProgress", { complete: "%{complete}", total: "%{total}" }),
            dataUploadedOfUnknown: t("uploaderDataProgressUnknown", { complete: "%{complete}" }),
            xTimeLeft: t("uploaderTimeLeft", { time: "%{time}" }),
            complete: t("uploaderComplete"),
            uploadComplete: t("uploaderUploadComplete"),
            uploadFailed: t("uploaderUploadFailed"),
            error: t("uploaderError"),
            showErrorDetails: t("uploaderErrorDetails"),
            done: t("uploaderDone"),
            // The block's own limit in its own words, as the server refuses a file over it.
            ...(limit ? { exceedsSize: t("fileTooLarge", { size: numberText(Math.round(limit / 1048576)) }) } : {}),
            youCanOnlyUploadFileTypes: t("fileTypeNotAccepted", { types: "%{types}" }),
            noDuplicates: t("uploaderDuplicate", { name: "%{fileName}" }),
            failedToUpload: t("uploaderFileFailed", { name: "%{file}" }),
            uploadStalled: t("uploaderStalled", { seconds: "%{seconds}" }),
            noInternetConnection: t("uploaderOffline"),
            connectedToInternet: t("uploaderOnline"),
        };
    }
    // What a refused or failed upload tells the reader: the server's own words for a refusal, as every other request shows them.
    function uploadFailure(xhr) {
        if (!xhr?.status) return t("requestFailed");
        let problem = {};
        try { problem = JSON.parse(xhr.responseText || "{}"); } catch { /* A proxy can answer without JSON. */ }
        if (problem === null || typeof problem !== "object") problem = {};
        const refusal = new ApiError(xhr.status, problem);
        if (signInNeeded(refusal, anonymous)) return t("signInThenRetry");
        return errorText(refusal, t(xhr.status === 429 ? "tooManyRequests" : "fileOperationFailed"));
    }
    function prepareUploader() {
        if (!upload) return Promise.resolve();
        return uploaderReady ??= loadUppy().then(({ Uppy, Dashboard, XHRUpload }) => {
            if (!root.isConnected) return;
            const limit = state?.maxFileSize || maxSize || null;
            const fileTypes = (state?.accept || root.dataset.accept || "").split(",").map(type => type.trim()).filter(Boolean);
            uploader = new Uppy({
                id: root.id || api, autoProceed: false,
                locale: { strings: uploaderStrings(limit), pluralize: count => count === 1 ? 0 : 1 },
                restrictions: { maxFileSize: limit, allowedFileTypes: fileTypes.length ? fileTypes : null },
                // Uppy refuses a file already in the list before it asks this.
                onBeforeFileAdded(file) {
                    const allowed = state?.canAdd ?? state?.canWrite;
                    if (readOnly || !allowed || saving || busy) return false;
                    return { ...file, meta: { ...file.meta, ...Object.fromEntries(["purpose", "label", "notes"].map(name => [name, upload.querySelector(`[data-attachment-${name}]`)?.value ?? ""])) } };
                },
            }).use(Dashboard, {
                target: upload.querySelector("[data-attachment-dashboard]"), inline: true, height: 280, width: "100%",
                // Files start when added; the block offers an explicit retry for failures.
                hideUploadButton: true, hideRetryButton: true, proudlyDisplayPoweredByUppy: false, showProgressDetails: true,
            }).use(XHRUpload, {
                endpoint: () => requestUrl().toString(),
                fieldName: "file", formData: true, bundle: false, limit: 1,
                allowedMetaFields: ["purpose", "label", "notes"],
                headers: () => ({ RequestVerificationToken: state?.antiforgeryToken, Accept: "application/json" }),
                // A lost response may follow a committed insert: never silently repeat that POST.
                shouldRetry: () => false,
                // A refusal fails with the block's words for it, which Uppy then shows on the file and in its notice.
                onAfterResponse(xhr) { if (xhr.status < 200 || xhr.status > 299) throw new Error(uploadFailure(xhr)); },
            });
            // Files added, and files uploaded to a record not saved yet, change the form without an input of their own: a bubbling
            // change tells the enclosing form, so its unsaved-changes prompt counts them.
            const edited = () => root.dispatchEvent(new Event("change", { bubbles: true }));
            uploader.on("files-added", files => { sendFiles(files.map(file => file.id)); edited(); });
            uploader.on("progress", () => queueMicrotask(syncUploadButton));
            uploader.on("file-removed", file => {
                // Completed-file cleanup must not dismiss a failed list refresh or another operation's error.
                if (file.id === problemFileId) {
                    const failed = failedFile();
                    if (failed) failUpload(failed.error, failed.id);
                    else clearUpload();
                }
                syncBusy(); resetDetails();
            });
            uploader.on("upload-success", () => {
                if (pending()) { pendingFiles = true; edited(); }
                uploaded.push({ id: null, operation: "upload" });
            });
            uploader.on("upload-error", (file, _error, response) => {
                const problem = uploadFailure(response);
                // A request that never got an answer carries Uppy's own English on the file; it takes the block's words too.
                if (file && uploader.getFile(file.id)) uploader.setFileState(file.id, { error: problem });
                failUpload(problem, file?.id); syncUploadButton();
            });
            syncBusy();
            // A retry that loaded the uploader takes back the notice the failed attempt left.
            if (loadFailed) { loadFailed = false; clearUpload(); }
        }).catch(() => {
            // Forgotten, so opening the dialog again tries again.
            uploaderReady = null; loadFailed = true;
            failUpload(t("uploaderLoadFailed"));
        });
    }
    async function sendFiles(ids) {
        if (!ids.length) return;
        uploading++; syncBusy();
        // upload()/autoProceed also retry every failed file in Uppy 6. Start only the named files through its public
        // per-file method, so adding a new file cannot silently repeat an earlier failed request. XHRUpload queues them.
        await Promise.all(ids.map(async id => {
            try { await uploader.retryUpload(id); }
            catch (error) {
                const problem = error.message || t("fileOperationFailed");
                if (uploader.getFile(id)) uploader.setFileState(id, { error: problem });
                failUpload(problem, id);
            }
        }));
        uploading--;
        if (transferring()) { syncBusy(); return; }
        // One reading of the list at a time: uploads that finish while it is read have it read once more, so a slower
        // answer never replaces a newer one.
        if (refreshing) { refreshAgain = true; syncBusy(); return; }
        refreshing = true; syncBusy();
        try {
            do {
                refreshAgain = false;
                const announced = uploaded.splice(0);
                await load(true);
                // A list that could not be read keeps saying so; otherwise the notice is the first failed file's, or nothing.
                if (state) { const failed = failedFile(); if (failed) failUpload(failed.error, failed.id); else clearUpload(); }
                dismissCompleted();
                for (const detail of announced) root.dispatchEvent(new CustomEvent("app-attachments:changed", { bubbles: true, detail }));
            } while (refreshAgain && root.isConnected);
        } finally { refreshing = false; syncBusy(); }
    }
    function render() {
        list.replaceChildren(); list.setAttribute("aria-busy", "false");
        if (form && !recordKey && !newUploads) { message.textContent = t("saveRecordBeforeFiles"); if (addButton) addButton.hidden = true; return; }
        if (!state) return;
        // No file storage is not an error of this page: a plain notice, and for an administrator the way to the setup screen.
        if (state.storage) {
            if (addButton) addButton.hidden = true;
            message.textContent = state.storage.message;
            if (state.storage.setupUrl) {
                const setup = document.createElement("a");
                setup.href = state.storage.setupUrl; setup.textContent = t("openDatabaseSetup");
                message.append(" ", setup);
            }
            return;
        }
        const canWrite = state.canWrite && !readOnly;
        // Someone may add files without being allowed to rename or remove the ones there.
        const canAdd = (state.canAdd ?? state.canWrite) && !readOnly;
        if (addButton) addButton.hidden = !canAdd && !unfinished();
        message.textContent = state.items.length ? "" : t("noFiles");
        for (const item of state.items) {
            const row = document.createElement("li");
            row.className = "app-attachment"; row.dataset.id = item.id;
            const name = document.createElement("a");
            name.className = "app-attachment-name"; name.textContent = item.fileName;
            name.href = requestUrl(item.id).toString();
            const meta = document.createElement("span");
            meta.className = "app-attachment-meta";
            meta.textContent = [item.purpose, item.label, sizeText(item.size), `${item.uploadedBy}, ${dateTimeText(item.uploadedAt)}`].filter(Boolean).join(" · ");
            row.append(name, meta);
            if (item.notes) { const notes = document.createElement("p"); notes.className = "app-attachment-notes"; notes.textContent = item.notes; row.append(notes); }
            if (canWrite) {
                const actions = document.createElement("span");
                actions.className = "app-attachment-actions";
                const renameButton = actionButton(t("renameFile"), () => rename(item));
                renameButton.dataset.attachmentAction = "rename";
                const removeButton = actionButton(t("removeFile"), () => remove(item));
                removeButton.dataset.attachmentAction = "remove";
                actions.append(renameButton, removeButton);
                row.append(actions);
            }
            list.append(row);
        }
        syncBusy();
    }
    // After the list is drawn again, focus goes back to the same file's control, found by the file's id; when the file is no
    // longer listed, to the list, or to the block's notice when the list is empty, which says what happened.
    function restoreFocus() {
        const target = focusAfter;
        focusAfter = null;
        if (!target || !root.isConnected) return;
        const row = [...list.children].find(item => item.dataset.id === String(target.id));
        const control = row?.querySelector(`[data-attachment-action="${target.action}"]`) ?? row?.querySelector(".app-attachment-name");
        if (control) { control.focus(); return; }
        if (target.gone) message.textContent = [target.gone, state?.items?.length ? "" : t("noFiles")].filter(Boolean).join(" ");
        const place = list.children.length ? list : message;
        place.tabIndex = -1;
        place.focus();
    }
    // A question in the page's own dialog instead of the browser's prompt or confirm. With a value it asks for text and
    // resolves to what was entered; without, it resolves to true. Cancel, Escape or closing resolves to null.
    function ask(text, acceptLabel, value = null) {
        return new Promise(resolve => {
            const box = document.createElement("dialog");
            box.className = "app-attachments-dialog app-attachments-ask";
            const id = `app-attachments-ask-${++askCount}`;
            box.setAttribute("aria-labelledby", id);
            const question = document.createElement(value === null ? "p" : "label");
            question.className = "app-attachments-ask-text";
            const caption = document.createElement("span");
            caption.id = id; caption.textContent = text;
            question.append(caption);
            let input = null;
            if (value !== null) {
                input = document.createElement("input");
                input.type = "text"; input.setAttribute("form", ""); input.required = true; input.maxLength = 260; input.autocomplete = "off";
                input.value = value;
                question.append(input);
            }
            const buttons = document.createElement("div");
            buttons.className = "app-attachments-ask-actions";
            const accept = actionButton(acceptLabel, () => {
                if (input && !input.reportValidity()) return;
                result = input ? input.value : true;
                box.close();
            });
            accept.dataset.askAccept = "";
            const cancel = actionButton(t("cancel"), () => box.close());
            cancel.dataset.askCancel = "";
            buttons.append(accept, cancel);
            box.append(question, buttons);
            let result = null;
            // Enter in the text accepts it; the field belongs to no form, so it never submits the record's.
            input?.addEventListener("keydown", event => { if (event.key === "Enter") { event.preventDefault(); accept.click(); } });
            box.addEventListener("close", () => { box.remove(); resolve(result); }, { once: true });
            root.append(box);
            box.showModal();
            if (input) input.select(); else cancel.focus();
        });
    }
    // The block's files, read again. A list read after uploads that cannot be read says so in the upload dialog too.
    async function load(afterUpload = false) {
        clear();
        if (form && !recordKey && !newUploads) { state = null; render(); return; }
        // The form's key when the first of a new record's files is listed; the form takes a new one after each save, and
        // the files stay under this one until they join the record.
        if (pending()) pendingKey ??= submissionKeyFor(form) ?? newSubmissionKey();
        list.setAttribute("aria-busy", "true");
        try {
            state = await request(requestUrl()); render();
            if (pending()) pendingFiles = state.items?.length > 0;
        } catch (error) {
            if (signInNeeded(error, anonymous)) { root.replaceWith(signInNotice(t("signInFiles"))); return; }
            state = null; render();
            const problem = errorText(error, t("filesLoadFailed"));
            if (afterUpload) failUpload(problem); else fail(problem);
        }
    }
    // The files sent ahead join the record the form has just saved, under the token their list handed out. Returns what to
    // tell the reader when they could not; the files then stay where they are, and the form's next save tries again.
    async function adopt(key) {
        try {
            await request(endpointUrl(api, ["new", pendingKey, "adopt"], {}, search()), {
                method: "POST", headers: { RequestVerificationToken: state?.antiforgeryToken }, body: { key },
            });
            pendingKey = null; pendingFiles = false;
            return null;
        } catch (error) { return errorText(error, t("filesNotAttached")); }
    }
    const idle = () => !(busy || saving || refreshing || !state || transferring());
    async function rename(item) {
        if (!idle()) return;
        const fileName = (await ask(t("newFileName", { name: item.fileName }), t("renameFile"), item.fileName))?.trim();
        if (fileName == null || fileName === item.fileName || !idle()) { focusAfter = { id: item.id, action: "rename" }; restoreFocus(); return; }
        clear(); busy = true; syncBusy(); message.textContent = t("renaming");
        focusAfter = { id: item.id, action: "rename", gone: t("fileNoLongerListed", { name: item.fileName }) };
        try {
            await request(requestUrl(item.id), {
                method: "PATCH", headers: { RequestVerificationToken: state.antiforgeryToken }, body: { fileName },
            });
            await load();
            root.dispatchEvent(new CustomEvent("app-attachments:changed", { bubbles: true, detail: { id: item.id, operation: "rename" } }));
        } catch (error) {
            fail(signInNeeded(error, anonymous) ? t("signInThenRetry") : errorText(error, t("fileOperationFailed")));
            message.textContent = "";
        } finally { busy = false; syncBusy(); restoreFocus(); }
    }
    async function remove(item) {
        if (!idle()) return;
        const confirmed = await ask(t("confirmRemoveFile", { name: item.fileName }), t("removeFile"));
        if (!confirmed || !idle()) { focusAfter = { id: item.id, action: "remove" }; restoreFocus(); return; }
        const id = item.id;
        clear();
        busy = true; syncBusy(); message.textContent = t("removing");
        // A file that is gone, as it should be, is told in words where focus lands.
        focusAfter = { id, action: "remove", gone: t("fileRemoved", { name: item.fileName }) };
        try {
            try {
                await request(requestUrl(id), {
                    method: "DELETE", headers: { RequestVerificationToken: state.antiforgeryToken },
                });
            } catch (error) {
                if (!(error instanceof ApiError)) throw error;
                focusAfter = { ...focusAfter, gone: t("fileNoLongerListed", { name: item.fileName }) };
                fail(signInNeeded(error, anonymous) ? t("signInThenRetry") : errorText(error, t("fileOperationFailed"))); message.textContent = ""; return;
            }
            await load();
            root.dispatchEvent(new CustomEvent("app-attachments:changed", { bubbles: true, detail: { id, operation: "remove" } }));
        } catch { fail(t("requestFailed")); message.textContent = ""; }
        finally { busy = false; syncBusy(); restoreFocus(); }
    }
    retryButton?.addEventListener("click", () => {
        if (!uploader || busy || saving || transferring()) return;
        clearUpload();
        sendFiles(uploader.getFiles().filter(file => file.error).map(file => file.id));
    });
    if (form) {
        registerAttachments(form, {
            // "working" while a request is under way, "queued" while files wait to upload or failed to; nothing once the block is gone.
            standing: () => !root.isConnected ? null : busy || refreshing || transferring() ? "working" : unfinished() ? "queued" : null,
            saving(value) { saving = value; syncBusy(); },
            listedIds: () => root.isConnected && pending() ? state?.items?.map(item => item.id) ?? [] : [],
            // Files waiting for a record not saved yet, or still waiting to upload: leaving the page would lose them.
            unsaved: () => root.isConnected && (pendingFiles || unfinished()),
        });
        const follow = async event => {
            busy = true; syncBusy();
            try {
                const key = event.detail?.record?.key ?? null;
                // A new record's files join it once it has a key, before the block lists the record's own.
                const problem = key && pendingKey && pendingFiles ? await adopt(key) : null;
                if (key && !pendingFiles) pendingKey = null;
                recordKey = key;
                await load();
                if (problem) fail(problem);
                return !problem;
            } finally { busy = false; syncBusy(); }
        };
        form.addEventListener("app-form:loaded", follow);
        form.addEventListener("app-form:saved", event => {
            const done = follow(event);
            event.detail.waitUntil?.(done);
        });
        render();
    } else load();
    return () => uploader?.destroy();
}

registerBlock("[data-app-attachments]", mountAttachments);
