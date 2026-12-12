/** @typedef {{key: string|null, checksum: string|null, values: Record<string, unknown>, capabilities: {create: boolean, update: boolean, delete: boolean}, readOnlyFields?: string[]}} FormRecord */
/** @typedef {{record: FormRecord, definitionVersion: string}} FormLoadedDetail */
/** @typedef {FormLoadedDetail & {details: object[], waitUntil: (task: Promise<unknown>) => void}} FormSavedDetail */
/** @typedef {{url: URL, afterSave?: () => unknown}} FormOpenDetail */

/**
 * @typedef {object} DetailBlock
 * @property {string} block
 * @property {() => object|false|null} pending
 * @property {() => boolean} [changed] Whether rows differ from those shown, with no checks run: the unsaved-changes prompt asks it.
 * @property {(result: object) => void} refused
 * @property {(result: object) => void} saved
 * @property {(record: FormRecord) => void} keyed
 */
/** @typedef {{standing: () => ("working"|"queued"|null), saving: (value: boolean) => void, unsaved?: () => boolean, listedIds?: () => (number|string)[]}} AttachmentBlock */
/** @typedef {{field: string, comparison: string, otherField?: string|null, literal?: string|null, kind: string}} FieldCondition */
/** @typedef {{field: string, action: string, match: string, conditions: FieldCondition[]}} FieldRule */
export {};
/** @typedef {(element: HTMLElement) => void | (() => void)} BlockMount */
/** @typedef {{prepare(): Promise<string|null>, reset(): void, dispose(): void}} FormPart */
/** @typedef {(element: HTMLElement, form: HTMLFormElement) => FormPart} FormPartMount */
/**
 * A form part a field pack registers for its control. The form shows each field's value from the record and then calls display on
 * the part that names that field; a part that names no field is called once every field is shown.
 * @typedef {FormPart & {
 *   field?: HTMLElement,
 *   control?: HTMLElement,
 *   root?: HTMLElement,
 *   display?: (record: FormRecord) => void,
 *   refresh?: () => void,
 * }} FieldControl
 * field: the [data-field] element the control shows. control: the element that carries the field's validity and that an error
 * links to, in place of the field. root: an element whose data-required says whether the field is required, for a control that
 * checks that itself; field rules change it. refresh: called when field rules change whether the field is required or enabled.
 */
