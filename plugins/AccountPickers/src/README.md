# Account picker providers

This package looks up Umbraco members and backoffice Users for account pickers. Add `AurorisNet.Umbraco.AppBlocks.PeoplePickerFormComponent` for the **Umbraco Account Picker** block that editors place in a form. It brings in this package.

A provider implements `IAccountPickerProvider`. `SearchAsync` and `ResolveAsync` receive an `IAccountPickerScope` that the provider defines, such as `UmbracoAccountScope` with its `UmbracoAccountType`. The [Umbraco Account Picker](../../../components/PeoplePickerFormComponent/src/README.md) describes the block and how to add another account source.
