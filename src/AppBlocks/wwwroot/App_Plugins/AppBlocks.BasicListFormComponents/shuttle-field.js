import { registerFormPart } from "../ApplicationBlocks/form-coordination.js";
import { mountShuttle } from "../ApplicationBlocks/field-controls.js";

// A Shuttle field's control. It keeps whether the field is required in its root's data-required, which field rules change, and
// carries the field's validity on its Selected list.
registerFormPart("[data-app-shuttle]", root => {
    const shuttle = mountShuttle(root);
    return {
        field: root.querySelector("[data-field]"), root, control: shuttle.control,
        display: shuttle.display, refresh: shuttle.refresh,
        prepare: async () => null, reset() {}, dispose() {},
    };
});
