# Account picker providers

The Umbraco Account Picker block looks up members and backoffice users in a form. This package includes the block, backoffice editor and account lookup services.

A provider implements `IAccountPickerProvider`. `SearchAsync` and `ResolveAsync` receive an `IAccountPickerScope` that the provider defines, such as `UmbracoAccountScope` with its `UmbracoAccountType`. The [Umbraco Account Picker](PeoplePickerFormComponent/README.md) describes the block and how to add another account source.
