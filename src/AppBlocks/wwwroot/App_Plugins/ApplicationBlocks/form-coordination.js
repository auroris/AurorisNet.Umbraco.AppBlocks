
// The contract between a form and its child blocks. Registrations remain private to the coordinator.
// Detail blocks supply pending/refused/saved/keyed; attachment blocks supply standing/saving.
// app-form:loaded and app-form:saved carry the record and any saved detail answers back to the blocks.
/** @type {WeakMap<HTMLFormElement, import("./contracts.js").DetailBlock[]>} */
const details = new WeakMap();
/** @type {WeakMap<HTMLFormElement, import("./contracts.js").AttachmentBlock[]>} */
const attachments = new WeakMap();
/** @type {WeakMap<HTMLFormElement, () => string|null>} */
const submissions = new WeakMap();
/** @param {HTMLFormElement} form @param {import("./contracts.js").DetailBlock} block */
export function registerDetails(form, block) {
    if (!details.has(form)) details.set(form, []);
    details.get(form).push(block);
}
/** @param {HTMLFormElement} form @param {import("./contracts.js").AttachmentBlock} block */
export function registerAttachments(form, block) {
    if (!attachments.has(form)) attachments.set(form, []);
    attachments.get(form).push(block);
}
export const detailsFor = form => details.get(form) ?? [];
export const attachmentsFor = form => attachments.get(form) ?? [];
export const setSubmissionKey = (form, read) => submissions.set(form, read);
export const submissionKeyFor = form => submissions.get(form)?.();

const blockTypes = new Map();
const mountedRoots = new Map();
// The selectors each element is mounted for, so scanning a root again, or a root inside one already scanned, mounts only
// what is new.
const mountedElements = new WeakMap();

// Marks an element as mounted for a purpose, such as a form or a panel, and answers whether it was not already. The mark
// lives here, in the one module every AppBlocks script shares, so two scans of the same markup never mount it twice.
export function claimElement(element, purpose) {
    const purposes = mountedElements.get(element) ?? new Set();
    if (purposes.has(purpose)) return false;
    purposes.add(purpose); mountedElements.set(element, purposes);
    return true;
}
export const releaseElement = (element, purpose) => { mountedElements.get(element)?.delete(purpose); };

function mountType(root, selector, mount, cleanups) {
    const found = root.matches?.(selector) ? [root, ...root.querySelectorAll(selector)] : root.querySelectorAll(selector);
    for (const element of found) {
        // An open panel owns its form, even when a new module also scans the document.
        if ([...mountedRoots.keys()].some(child => child !== root && root.contains(child) && child.contains(element))) continue;
        if (!claimElement(element, selector)) continue;
        const cleanup = mount(element);
        cleanups.push(() => { releaseElement(element, selector); if (typeof cleanup === "function") cleanup(); });
    }
}

/** @param {string} selector @param {import("./contracts.js").BlockMount} mount */
export function registerBlock(selector, mount) {
    if (blockTypes.get(selector) === mount) return;
    blockTypes.set(selector, mount);
    // A root a page has since taken out of the document is left alone.
    for (const [root, cleanups] of mountedRoots) if (root.isConnected) mountType(root, selector, mount, cleanups);
}

// Mounts the registered blocks under root, and those of modules that register later. Mounting a root again mounts only
// the blocks added since; the function returned releases every block mounted under it.
export function mountBlocks(root) {
    let cleanups = mountedRoots.get(root);
    if (!cleanups) { cleanups = []; mountedRoots.set(root, cleanups); }
    for (const [selector, mount] of blockTypes) mountType(root, selector, mount, cleanups);
    return () => {
        if (mountedRoots.get(root) !== cleanups) return;
        mountedRoots.delete(root);
        for (const cleanup of cleanups.splice(0)) cleanup();
    };
}

const partTypes = new Map();
const mountedForms = new Map();

function mountParts(form, parts, selector, mount) {
    for (const element of form.querySelectorAll(selector)) parts.push(mount(element, form));
}

/** @param {string} selector @param {import("./contracts.js").FormPartMount} mount */
export function registerFormPart(selector, mount) {
    if (partTypes.get(selector) === mount) return;
    partTypes.set(selector, mount);
    for (const [form, parts] of mountedForms) mountParts(form, parts, selector, mount);
}

/** @type {WeakMap<HTMLFormElement, ReturnType<typeof formPartsFor>>} */
const partHandles = new WeakMap();
// The parts a mounted form already has, for a block inside it that sends on its own, such as a Tabular block saving its rows
// with the form's anti-spam controls: prepare and reset, without mounting the parts again. Null for a form not mounted.
export const formPartsOf = form => partHandles.get(form) ?? null;

export function formPartsFor(form) {
    const parts = [];
    mountedForms.set(form, parts);
    for (const [selector, mount] of partTypes) mountParts(form, parts, selector, mount);
    const handle = {
        /** The form's parts, including those of a module that registers later. @type {import("./contracts.js").FieldControl[]} */
        all: parts,
        async prepare() {
            for (const part of parts) {
                const refusal = await part.prepare();
                if (refusal) return refusal;
            }
            return null;
        },
        reset() { for (const part of parts) part.reset(); },
        dispose() {
            mountedForms.delete(form);
            if (partHandles.get(form) === handle) partHandles.delete(form);
            for (const part of parts) part.dispose();
        },
    };
    partHandles.set(form, handle);
    return handle;
}
