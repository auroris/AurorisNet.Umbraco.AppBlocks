/** @typedef {{key: string|null, checksum: string|null, values: Record<string, unknown>, capabilities: {create: boolean, update: boolean, delete: boolean}, readOnlyFields?: string[]}} FormRecord */
/** @typedef {{record: FormRecord, definitionVersion: string}} FormLoadedDetail */
/** @typedef {FormLoadedDetail & {details: object[], waitUntil: (task: Promise<unknown>) => void}} FormSavedDetail */
/** @typedef {{url: URL, afterSave?: () => unknown}} FormOpenDetail */

/**
 * @typedef {object} DetailBlock
 * @property {string} block
 * @property {() => object|false|null} pending
 * @property {(result: object) => void} refused
 * @property {(result: object) => void} saved
 * @property {(record: FormRecord) => void} keyed
 */
/** @typedef {{standing: () => ("working"|"queued"|null), saving: (value: boolean) => void}} AttachmentBlock */
/** @typedef {{field: string, comparison: string, otherField?: string|null, literal?: string|null, kind: string}} FieldCondition */
/** @typedef {{field: string, action: string, match: string, conditions: FieldCondition[]}} FieldRule */
export {};
/** @typedef {(element: HTMLElement) => void | (() => void)} BlockMount */
/** @typedef {{prepare(): Promise<string|null>, reset(): void, dispose(): void}} FormPart */
/** @typedef {(element: HTMLElement, form: HTMLFormElement) => FormPart} FormPartMount */
