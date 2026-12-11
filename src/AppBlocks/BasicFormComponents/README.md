# Basic field blocks

The field blocks editors place in an AppBlocks form to edit or show one field of its record: **Text box** (`appText`), **Text area** (`appTextArea`), **Number** (`appNumber`), **Date** (`appDate`), **Time** (`appTime`), **Date and time** (`appDateTime`), **Checkbox** (`appCheckbox`), **Color picker** (`appColor`) and **Display value** (`appDisplay`), with the **Email link** block (`appEmailLink`), which builds a `mailto:` link from the form's fields.

`AurorisNet.Umbraco.AppBlocks` installs this package. Each field block is an `IAppFieldBlock`: the form renders the field's label, required mark, help text and error line, and the block's view renders its control inside them. The package carries the blocks' definitions, views, page scripts and backoffice previews.

The [fields guide](../../../docs/fields.md), [Color picker](../../../docs/color-picker.md), [Display value](../../../docs/display-value.md) and [Email link](../../../docs/email-link.md) describe the blocks' settings.
