# List field blocks

The field blocks that offer choices in an AppBlocks form: **Select** (`appSelect`), **Searchable select** (`appSearchSelect`) and **Shuttle** (`appShuttle`). Each takes its choices from the field's own or from a published list of values, which an editor picks with the **Application: List of values** data type this package installs.

`AurorisNet.Umbraco.AppBlocks` installs this package. Each block is an `IAppFieldBlock`: the form renders the field's label, required mark, help text and error line, and the block's view renders its control inside them. The Searchable select uses the [Tom Select](https://tom-select.js.org/) bundle under `src/wwwroot/App_Plugins/ApplicationBlocks`, generated from `tools/tom-select`.

The [fields guide](../../../docs/fields.md), [Searchable select](../../../docs/searchable-select.md) and [Shuttle](../../../docs/shuttle.md) describe the blocks' settings.
