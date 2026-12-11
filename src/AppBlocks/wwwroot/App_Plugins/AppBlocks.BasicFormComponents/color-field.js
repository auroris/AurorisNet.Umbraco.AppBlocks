import { registerFormPart } from "../ApplicationBlocks/form-coordination.js";

// The text field owns the value: a native color input alone cannot represent an empty field.
export function mountColor(root) {
    const field = root.querySelector("[data-field]");
    const picker = root.querySelector("[data-color-picker]");
    const clear = root.querySelector("[data-color-clear]");
    function display() {
        const valid = /^#[0-9a-f]{6}$/i.test(field.value);
        picker.value = valid ? field.value : "#000000";
        root.dataset.empty = String(!valid);
        picker.disabled = field.disabled;
        clear.disabled = field.disabled || !field.value;
    }
    function changed() {
        field.dispatchEvent(new Event("input", { bubbles: true }));
        field.dispatchEvent(new Event("change", { bubbles: true }));
    }
    function pick() {
        if (field.matches(":disabled")) return;
        field.value = picker.value;
        changed();
    }
    picker.addEventListener("input", pick);
    picker.addEventListener("change", pick);
    clear.addEventListener("click", () => {
        if (field.matches(":disabled")) return;
        field.value = "";
        changed();
        field.focus();
    });
    field.addEventListener("input", display);
    field.addEventListener("change", display);
    return { display };
}

// A Color picker field's control. The form shows the field's value and then this control, and field rules refresh it when they
// change whether the field is enabled.
registerFormPart("[data-app-color]", root => {
    const { display } = mountColor(root);
    return { field: root.querySelector("[data-field]"), display, refresh: display, prepare: async () => null, reset() {}, dispose() {} };
});
