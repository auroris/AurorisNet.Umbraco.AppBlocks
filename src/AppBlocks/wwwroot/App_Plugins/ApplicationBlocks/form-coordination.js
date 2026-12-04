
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

function mountType(root, selector, mount, cleanups) {
    for (const element of root.querySelectorAll(selector)) {
        // An open panel owns its form, even when a new module also scans the document.
        if ([...mountedRoots.keys()].some(child => child !== root && root.contains(child) && child.contains(element))) continue;
        const cleanup = mount(element);
        if (cleanup) cleanups.push(cleanup);
    }
}

/** @param {string} selector @param {import("./contracts.js").BlockMount} mount */
export function registerBlock(selector, mount) {
    if (blockTypes.get(selector) === mount) return;
    blockTypes.set(selector, mount);
    for (const [root, cleanups] of mountedRoots) mountType(root, selector, mount, cleanups);
}

export function mountBlocks(root) {
    const cleanups = [];
    mountedRoots.set(root, cleanups);
    for (const [selector, mount] of blockTypes) mountType(root, selector, mount, cleanups);
    return () => {
        mountedRoots.delete(root);
        for (const cleanup of cleanups) cleanup();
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

export function formPartsFor(form) {
    const parts = [];
    mountedForms.set(form, parts);
    for (const [selector, mount] of partTypes) mountParts(form, parts, selector, mount);
    return {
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
            for (const part of parts) part.dispose();
        },
    };
}
