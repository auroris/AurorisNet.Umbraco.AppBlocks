import { registerFormPart } from "../ApplicationBlocks/form-coordination.js";
import { mountSearchSelect } from "../ApplicationBlocks/search-select.js";

// A Searchable select field's control. Tom Select takes over the select when the form first shows a record, so a form whose record
// does not load keeps its plain select. Until then the field itself carries its validity.
registerFormPart("[data-app-search-select]", root => {
    let picker;
    return {
        field: root.querySelector("[data-field]"), root,
        get control() { return picker?.control; },
        display(record) { picker ??= mountSearchSelect(root); picker.display(record); },
        refresh() { picker?.refresh(); },
        prepare: async () => null, reset() {},
        dispose() { picker?.dispose(); },
    };
});
