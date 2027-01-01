# Localisation

AppBlocks ships English and French visitor messages for Canadian sites. To add a language or change a translation, use the text IDs below in your Umbraco dictionary, site translation files or a custom text source. The rendered blocks and browser controls use the same translations. Form requests send the published page culture as `appCulture`. The API matches it against the site's configured Umbraco languages, ignoring case. An unconfigured value keeps the request's negotiated culture.

Backoffice diagnostics and provider errors can appear in English or the provider's language.

Texts that an editor types on a block, such as a heading, a field's label or an Actions block's button labels, are content. Umbraco's language variants translate them.

The IDs cover the visitor-facing block controls, form and attachment validation, tabular forms, schedules, anti-spam checks, report notices and paper-report access messages.

## Shipped languages

AppBlocks ships French (`fr`) for every id listed below. A page that Umbraco serves in French, or in a regional French such as `fr-CA` or `fr-FR`, shows the French texts with nothing to install. A page in any other language keeps the English.

The shipped texts are the last source asked. A dictionary item, or a source of your own, that answers the same id in the page's culture wins. A site therefore rewords one French text by adding that one item.

Each language is a JSON object of id to text, one file per culture, embedded in the assembly that ships it:

```json
{ "saved": "Enregistré.", "uploaderFilesSelected": "{count} fichiers sélectionnés" }
```

A culture reads its own file and then its parent's for the ids its own leaves out, so a `fr-CA.json` needs only the texts where Canadian French differs from `fr.json`. Placeholders keep the names or numbers the English gives them, as described under [Placeholders](#placeholders).

A site or a package adds a language, or a regional variant, the same way: it embeds its files under a name prefix of its own and registers its assembly.

```xml
<ItemGroup>
  <EmbeddedResource Include="Localisation/*.json" LogicalName="MySite.AppBlocksTexts.%(Filename)%(Extension)" WithCulture="false" />
</ItemGroup>
```

```csharp
builder.Services.AddAppBlocksTranslations(typeof(MySiteComposer).Assembly, "MySite.AppBlocksTexts.");
```

Registering an assembly twice has no further effect. Without a prefix, `AddAppBlocksTranslations` reads files named `AppBlocks.Localisation.<culture>.json`, as AppBlocks names its own.

A companion ships the ids its own blocks use. When two assemblies translate the same id for the same culture, the first registered wins. To reword a shipped text, use the dictionary or a source of your own.

## From the Umbraco dictionary

1. In **Translation**, create a dictionary item with the key `AppBlocks`.
2. Under it, create one item per text, keyed `AppBlocks.<id>`, such as `AppBlocks.saved`. A child keyed by the id alone, `saved`, works too.
3. Give each item its translation in each language the site serves.

A page then shows the translation for the culture Umbraco serves it in. An id with no item, or an item with no translation for that culture, keeps the English. The dictionary is read once per request.

## From a source of your own

A site that keeps its texts elsewhere implements `IAppBlocksTextSource` and registers it:

```csharp
using AurorisNet.AppBlocks.Blocks;

public sealed class SiteTexts(SiteTranslations translations) : IAppBlocksTextSource
{
    // Null for an id this source does not know, so the next source, and then the English, answers.
    public string? Get(string id) => translations.Find("appblocks", id);

    // Every id this source knows for the current culture, for the page's scripts.
    public IReadOnlyDictionary<string, string> All() => translations.All("appblocks");
}
```

```csharp
builder.Services.AddScoped<IAppBlocksTextSource, SiteTexts>();
```

AppBlocks registers `UmbracoDictionaryTextSource` the same way. The sources are asked in the order they were registered, and the first that answers an id with text wins; the [shipped languages](#shipped-languages) are asked after all of them. Both members answer for the current request's culture.

## Messages from your own form class

A [form class](business-rules.md) writes its own refusals, field labels and choices. Take them from `AppBlocksText`, the service the blocks use, with an id of your own and the English beside it. Inject it, and register the class as scoped:

```csharp
using AurorisNet.AppBlocks.Blocks;
using AurorisNet.AppBlocks.Forms;

public sealed class NoticeResource(AppBlocksText text, NoticeStore notices) : FormResource<NoticeInput, NoticeInput>
{
    public override string Alias => "notices";
    public override IReadOnlyList<FormField> Fields => [
        new("title", text["noticeTitle", "Title"], "text", Required: true, MaxLength: 200),
        new("status", text["noticeStatus", "Status"], "text", Choices: [
            new("P", text["noticePublished", "Published"]), new("H", text["noticeHidden", "Hidden"])]),
    ];

    protected override async Task<FormResult> CreateAsync(NoticeInput input, FormExecutionContext context, CancellationToken ct)
    {
        if (input.EndsAt < input.StartsAt)
            return FormResult.Invalid("endsAt", text["noticeEndsFirst", "Choose an end time on or after the start time."]);
        return await notices.AddAsync(input, context, ct);
    }
    // ...
}
```

Put the French in a file named `fr.json` in the class's own project, and embed and register it as [Shipped languages](#shipped-languages) shows:

```json
{
  "noticeTitle": "Titre",
  "noticeStatus": "État",
  "noticePublished": "Publié",
  "noticeHidden": "Masqué",
  "noticeEndsFirst": "Choisissez une heure de fin égale ou postérieure à l’heure de début."
}
```

```csharp
builder.Services.AddAppBlocksTranslations(typeof(NoticeResource).Assembly, "Notices.Localisation.");
```

- The text follows the page the form is on, when the page renders and when the form is saved. An id without a translation shows the English.
- Begin the ids with a word of your own, so that they never meet those of AppBlocks or of another package. An Umbraco dictionary item, `AppBlocks.noticeTitle`, can reword them as it can the shipped texts.
- Store the value of a choice, never its label: `P` and `H` above are the same in both languages.
- Code that no service can be injected into, such as an input record's `Validate` method, can use `VisitorText.Text["noticeEndsFirst", "..."]`. It answers the same while a form is loaded or saved. While a page renders it knows only the texts AppBlocks ships.
- Label a field on the form block itself when an editor should write it. Umbraco's language variants translate that label.

## How the texts reach the page

Server-rendered views ask `AppBlocksText`, a scoped service, with the id and its English: `Text["saved", "Saved."]`. A companion's own views can inject it and use their own ids the same way.

For the browser runtime, the page carries every replacement the sources know, the shipped languages' included, in a JSON script element at the end of the body:

```html
<script type="application/json" data-appblocks-strings>{"saved":"Enregistré.","confirmDelete":"Supprimer cet enregistrement?"}</script>
```

The runtime takes the ids it knows from it and keeps its English for the rest. A page whose sources know no replacement carries no element.

## Placeholders

Some texts carry values.

- The browser runtime's texts name them in braces, such as `{count}` and `{name}`. A replacement writes the same names wherever its language puts them.
- In `uploaderDropOrBrowse`, `{browse}` is where the `uploaderBrowse` link goes.
- A text with a count has one id for one and another id for any other number, such as `uploaderFileSelected` and `uploaderFilesSelected`.
- The schedule's server-rendered texts number their values, `{0}` and `{1}`, as .NET composite formatting does. A replacement whose placeholders differ from the English falls back to the English.

## Dates, times and sizes

The browser runtime formats dates, times and file sizes for the page's language, `document.documentElement.lang`, so a layout that writes `<html lang="fr-CA">` gets French dates. A page that names no language, or one the browser does not know, gets the browser's own. The attachment uploader is the exception: it writes its queued files' sizes and the time an upload has left in its own short English units, such as `2.4 MB` and `1m 5s`. Server-rendered dates, such as the schedule's column headings and window, follow the culture Umbraco serves the page in.

## Browser runtime texts

| Id | English |
| --- | --- |
| `printRequestFailed` | Print request failed ({status}). |
| `printDialog` | Print report |
| `printSettings` | Print settings |
| `printDestination` | Destination |
| `printRows` | Rows |
| `printMatchingRows` | All matching rows |
| `printCurrentPage` | Current page |
| `printPaper` | Paper size |
| `printOrientation` | Orientation |
| `printPortrait` | Portrait |
| `printLandscape` | Landscape |
| `printLoading` | Loading print destinations… |
| `printPreviewTitle` | Print document preview |
| `printPreviewNote` | Preview is a snapshot, valid for five minutes. Printer receipts confirm submission to the printer service. |
| `printRefreshPreview` | Refresh preview |
| `printClose` | Close |
| `printPreparing` | Preparing preview… |
| `printDownload` | Download PDF |
| `printRowsReady` | {rows} of {total} rows ready. |
| `printSubmitting` | Submitting document… |
| `printFallback` | PDF generation was unavailable. Downloaded printable HTML instead. |
| `printDownloaded` | PDF downloaded. |
| `printReceipt` | Submitted to {printer}. Job {job} · {pages} pages. |
| `printCheckQueue` | Check the printer or queue before submitting again. |
| `printNoDestinations` | No print destinations are available. |
| `pickerFind` | Find account |
| `pickerSelectedAccount` | Selected account |
| `pickerClear` | Clear selection |
| `pickerManual` | Enter manually |
| `pickerUseMyDetails` | Use my details |
| `pickerOwnUnavailable` | Your account is not available in this picker. |
| `pickerSignIn` | Sign in to choose an account. |
| `pickerChecking` | Checking the selection… |
| `pickerSelected` | {name} selected. |
| `pickerCached` | Using a recent cached result. |
| `pickerUnavailable` | This selection could not be validated. Try again. |
| `pickerCleared` | Account cleared. |
| `pickerUnlinked` | Directory link cleared. Enter the person’s details. |
| `pickerAllowPopup` | Allow popups for this site, then try again. |
| `pickerQuery` | Name or username |
| `pickerSearch` | Search |
| `pickerResults` | Matching accounts |
| `pickerEmpty` | No matching accounts. Try another name. |
| `pickerOpenFromForm` | Open this search from the form. |
| `pickerMinLength` | Enter at least {count} characters to search. |
| `pickerSearching` | Searching… |
| `pickerClosed` | The form has closed. Reopen it to choose an account. |
| `pickerLimit` | Showing up to {count} matches. Refine your search if needed. |
| `pickerOneMatch` | One match. Select a result. |
| `pickerMatches` | {count} matches. Select a result. |
| `pickerSearchFailed` | The search could not be completed. Try again. |
| `pickerMember` | Member |
| `pickerUser` | Backoffice User |
| `loading` | Loading… |
| `saving` | Saving… |
| `deleting` | Deleting… |
| `uploading` | Uploading… |
| `uploadProgress` | Uploading {progress}% |
| `removing` | Removing… |
| `saved` | Saved. |
| `copied` | Copied. |
| `copyFailed` | The value could not be copied. |
| `yes` | Yes |
| `no` | No |
| `currentValue` | {value} (current value) |
| `noMatchingChoices` | No matching choices |
| `useTypedChoice` | Use “{value}” |
| `enterOrSelect` | Enter or select a value. |
| `removeChoice` | Remove selection |
| `chooseAvailable` | Select an available choice. |
| `requestFailed` | The request could not be completed. |
| `requestFailedRetained` | The request could not be completed. Your entries are still here. |
| `signInForm` | Sign in to use this form. |
| `signInFiles` | Sign in to see the files. |
| `signInRows` | Sign in to see the rows. |
| `signInThenRetry` | Sign in, then try again. |
| `antiSpamUnavailable` | The anti-spam check could not load. Check your connection or anything blocking it, then reload the page. |
| `antiSpamIncomplete` | Complete the anti-spam check, then try again. |
| `shuttleOneLine` | The selected values must be one line of CSV. |
| `shuttleInvalid` | The selected CSV is invalid. |
| `shuttleUnique` | Selected values must be unique and non-empty. |
| `shuttleRequired` | Select at least one item. |
| `shuttleSelected` | {count} selected. |
| `shuttleOrder` | {count} selected. Order: {order}. |
| `shuttleOrderNone` | none |
| `formForbidden` | You do not have access to this form. |
| `recordNotFound` | The record was not found. |
| `formLoadFailed` | The form could not be loaded. |
| `confirmDelete` | Delete this record? |
| `rowsRefusedRecordSaved` | The record was saved, but its rows were not. Correct the rows marked below and save again. |
| `rowsRefusedNothingSaved` | Nothing was saved. Correct the rows marked below and save again. |
| `operationForbidden` | This operation is not permitted. |
| `tooLarge` | Your submission is too large. Shorten your entries and try again. |
| `tooManyRequests` | Too many attempts. Wait a minute and try again. |
| `operationFailed` | The operation failed. Reload the page if the record has changed. |
| `saveRecordBeforeFiles` | Save the record before adding files. |
| `openDatabaseSetup` | Open database setup |
| `noFiles` | No files yet. |
| `renameFile` | Rename |
| `newFileName` | New filename for {name}: |
| `renaming` | Renaming… |
| `removeFile` | Remove |
| `confirmRemoveFile` | Remove {name}? |
| `fileRemoved` | {name} was removed. |
| `fileNoLongerListed` | {name} is no longer in the list. |
| `filesLoadFailed` | The files could not be loaded. |
| `filesNotAttached` | The record was saved, but its files could not be attached to it. Save again to retry. |
| `fileTooLarge` | The file is larger than the {size} MB this block accepts. |
| `fileOperationFailed` | The operation failed. |
| `filesBeforeSave` | Finish uploading or remove any pending or failed files, then save again. |
| `filesWorking` | Wait for file changes to finish, then try again. |
| `fileTypeNotAccepted` | Files of this type are not accepted here. Accepted: {types}. |
| `uploaderLoadFailed` | The file uploader could not load. Reload the page to try again. |
| `uploaderTitle` | File uploader |
| `uploaderDropOrBrowse` | Drop files here or {browse} |
| `uploaderBrowse` | browse files |
| `uploaderDropHint` | Drop your files here |
| `uploaderAddMore` | Add more |
| `uploaderAddMoreFiles` | Add more files |
| `uploaderAddingMoreFiles` | Adding more files |
| `uploaderBack` | Back |
| `uploaderFileSelected` | {count} file selected |
| `uploaderFilesSelected` | {count} files selected |
| `uploaderFileAdded` | {count} more file added |
| `uploaderFilesAdded` | {count} more files added |
| `uploaderRemoveFile` | Remove file |
| `uploaderCancel` | Cancel |
| `uploaderCancelUpload` | Cancel upload |
| `uploaderUploadingFile` | Uploading {count} file |
| `uploaderUploadingFiles` | Uploading {count} files |
| `uploaderFileProgress` | {complete} of {count} file uploaded |
| `uploaderFilesProgress` | {complete} of {count} files uploaded |
| `uploaderDataProgress` | {complete} of {total} |
| `uploaderDataProgressUnknown` | {complete} of unknown |
| `uploaderTimeLeft` | {time} left |
| `uploaderComplete` | Complete |
| `uploaderUploadComplete` | Upload complete |
| `uploaderUploadFailed` | Upload failed |
| `uploaderError` | Error |
| `uploaderErrorDetails` | Show error details |
| `uploaderDone` | Done |
| `uploaderDuplicate` | {name} is already in the list. |
| `uploaderFileFailed` | {name} could not be uploaded. |
| `uploaderStalled` | The upload has made no progress for {seconds} seconds. |
| `uploaderOffline` | No internet connection. |
| `uploaderOnline` | Connected to the internet again. |
| `sizeBytes` | {size} B |
| `sizeKilobytes` | {size} KB |
| `sizeMegabytes` | {size} MB |
| `noRows` | No rows yet. |
| `earlierRows` | Load earlier entries |
| `deleteRow` | Delete |
| `undoDelete` | Undo |
| `deleteRowNumber` | Delete row {number} |
| `undoDeleteRowNumber` | Undo deleting row {number} |
| `rowMarkedDeleted` | Row {number} will be deleted when you save. |
| `cellInRow` | {column}, row {number} |
| `saveRecordBeforeRows` | Save the record before adding rows. |
| `reloadRows` | Reload rows |
| `rowsLoadFailed` | The rows could not be loaded. |
| `rowNumber` | Row {number} |
| `rowConflict` | This row was changed elsewhere. Reload the rows to see the latest version; unsaved edits here will be lost. |
| `rowsSaveFailed` | The rows could not be saved. |
| `rowsSaveFailedReload` | The rows could not be saved. Reload the page and try again. |
| `nothingToSave` | Nothing to save. |
| `fieldMinLength` | Use at least {count} characters. |
| `fieldRangeBetween` | Enter a number from {minimum} to {maximum}. |
| `fieldMinimum` | Enter {minimum} or more. |
| `fieldMaximum` | Enter {maximum} or less. |
| `fieldNumber` | Enter a number. |
| `fieldDate` | Enter a complete date. |
| `fieldTime` | Enter a complete time. |
| `fieldDateTime` | Enter a complete date and time. |
| `fieldWholeMinutes` | Enter a time in whole minutes, without seconds. |
| `fieldEmail` | Enter an email address, such as name@example.com. |
| `fieldUrl` | Enter a web address, such as https://example.com. |

The form and tabular runtime also shows `fieldRequired`, `fieldInvalid` and `fieldLength`, which are listed under [Validation](#validation-and-report-notices), for the checks it makes before it sends anything. A browser words those checks in its own language, whatever the page's, so its wording appears only for a check that a script of the page set itself.

## Server-rendered texts

| Id | English |
| --- | --- |
| `signInToUsePage` | Sign in with an account permitted to use this page. |
| `signInToUseForm` | Sign in to use this form. |
| `formInvalid` | This form has an invalid resource or field configuration. |
| `save` | Save |
| `openForm` | Open form |
| `closeForm` | Close form |
| `cancel` | Cancel |
| `delete` | Delete |
| `print` | Print |
| `sendEmail` | Send email |
| `selectValue` | Select a value |
| `searchChoices` | Search choices |
| `searchOrEnter` | Search or enter a value |
| `choicesUnavailable` | The choices for this field are not available. Try reloading the page. |
| `chooseColorFor` | Choose a color for {label} |
| `clearColorFor` | Clear color for {label} |
| `clear` | Clear |
| `copy` | Copy |
| `copyField` | Copy {label} |
| `today` | Today |
| `todayFor` | Today: {label} |
| `colorFormat` | Enter a color in #RRGGBB format, such as #2a5d8f. |
| `honeypotLabel` | Leave this empty |
| `shuttleAvailable` | Available |
| `shuttleSelectedHeading` | Selected (in order) |
| `shuttleMoveItems` | Move items |
| `shuttleAdd` | Add → |
| `shuttleAddAll` | Add all → |
| `shuttleRemove` | ← Remove |
| `shuttleRemoveAll` | ← Remove all |
| `shuttleReorder` | Reorder selected items |
| `shuttleTop` | Top |
| `shuttleUp` | Up |
| `shuttleDown` | Down |
| `shuttleBottom` | Bottom |
| `attachmentsSignIn` | Sign in to see the files. |
| `attachmentsNoOwner` | Place this Attachments block inside a form or configure an owner resource. |
| `attachmentsLabel` | Label |
| `attachmentsNotes` | Notes |
| `attachmentsPurpose` | Purpose |
| `attachmentsChoosePurpose` | Choose a purpose |
| `attachmentsAdd` | Add files |
| `attachmentsClose` | Close |
| `attachmentsUpload` | Upload |
| `attachmentsRetry` | Retry failed uploads |
| `attachmentsUploadHelp` | Files upload as soon as you add them. These details apply to files added next. |
| `tabularSignIn` | Sign in to see the rows. |
| `tabularNoOwner` | Place this Tabular form block inside a form or configure an owner resource. |
| `tabularEmpty` | No rows yet. |
| `tabularActions` | Actions |
| `tabularAddRow` | Add row |
| `tabularSaveRows` | Save rows |
| `scheduleSignIn` | Sign in to see the schedule. |
| `scheduleCaption` | Schedule |
| `scheduleNavigation` | Schedule window |
| `scheduleEarlier` | Earlier |
| `scheduleToday` | Today |
| `scheduleLater` | Later |
| `scheduleJumpTo` | Jump to |
| `scheduleMonths` | Months |
| `scheduleQuarters` | Quarters |
| `scheduleQuarter` | Q{0} {1} |
| `scheduleWindow` | {0} to {1} |
| `scheduleBarRange` | {0} to {1} |
| `scheduleBarOnward` | {0} onward |
| `scheduleOpenLink` | Open link |
| `scheduleClose` | Close |
| `scheduleLegend` | Legend |
| `scheduleNoRows` | The schedule has no rows to show. |
| `scheduleNoRowsWithBars` | No rows have bars between {0} and {1}. |
| `scheduleNoBars` | No bars between {0} and {1}. |
| `scheduleOneRowHidden` | 1 row with no items in this window is hidden. |
| `scheduleRowsHidden` | {0} rows with no items in this window are hidden. |
| `scheduleDenied` | You do not have access to this schedule's data. |
| `scheduleUnavailable` | The schedule's data is not available right now. Try again later or ask an administrator. |
| `scheduleTooMuchData` | This schedule has more data than it can show. Ask an administrator to narrow it. |
| `scheduleTooManyColumns` | Select a valid schedule window with fewer columns. |
| `scheduleNoRowsSource` | This schedule has no rows source. |
| `scheduleNoBarsSource` | This schedule has no bars source. |
| `scheduleUnknownSource` | This schedule's source {0} is not published. |

`tabularAddRow` and `tabularSaveRows` apply while the block's own **Add label** and **Save label** keep their defaults; a label the editor wrote is shown as written.

## Validation and report notices

| Id | English |
| --- | --- |
| `formObject` | Form values must be an object. |
| `duplicateField` | Duplicate field. |
| `fieldLocked` | This field cannot be changed through this form. |
| `fieldColor` | Enter a color in #RRGGBB format, such as #2a5d8f. |
| `fieldCsv` | Use a single line of CSV with unique, non-empty values. |
| `fieldRequired` | A value is required. |
| `fieldInvalid` | Enter a valid value. |
| `fieldLength` | Use at most {0} characters. |
| `fieldRange` | The number is outside the allowed range. |
| `fieldChoices` | Select available choices. |
| `fieldChoice` | Select an available choice. |
| `formDefinitionInvalid` | The form definition is not valid. |
| `formChanged` | This form has changed. Reload the page before saving. |
| `recordChanged` | This record has changed. Reload it before saving. |
| `parentFormSettings` | Check the parent form, its key parameter and the detail link field. |
| `parentAncestor` | A form cannot be its own ancestor. |
| `parentLoad` | The parent form cannot be loaded. |
| `parentLocked` | The parent record cannot be changed through this form. |
| `formRecord` | Enter a form record. |
| `formRecordType` | The value must match the form's input record. |
| `formUnknownProperty` | The form does not accept the property '{0}' at {1}. |
| `formInvalidProperty` | The value at {0} has an invalid type or format. |
| `rowsOnce` | Submit changes for each tabular block only once per request. |
| `rowsUnknownBlock` | This form has no detail block for these rows. |
| `rowsOwnOwner` | This Tabular form block names its own owner, so its rows save on their own. |
| `rowsSourceUnpublished` | The data source {0} is not a published data source. |
| `rowsUnavailable` | These rows are not available right now. Try again later or ask an administrator. |
| `rowsReadOnly` | This tabular form is read only. |
| `rowsChanged` | These rows have changed. Reload the page before saving. |
| `rowsNoKey` | This record has no key, so its rows cannot be saved with it. |
| `fileWrongRecord` | This file does not belong to the record. |
| `fileMultipart` | Send the file as multipart form data. |
| `fileChoose` | Choose a file to upload. |
| `fileNameInvalid` | Use a filename of at most 260 characters, without path separators or special characters. |
| `fileCountReached` | This record already has the maximum of {0} files. |
| `fileUploadTotal` | Uploading this file would exceed the total file size allowed for this record. |
| `filePurposeChoice` | Choose one of the purposes the block offers. |
| `fileLabelLength` | Use at most 200 characters for the purpose and the label. |
| `fileNotesLength` | Use at most 1000 characters for the notes. |
| `fileNameJson` | Send the filename as JSON. |
| `fileNameType` | The filename must use a file type this block accepts. |
| `fileKeyJson` | Send the record's key as JSON. |
| `fileAdoptKey` | Provide the record key for these files. |
| `fileWrongSubmission` | This submission does not belong to the record. |
| `fileCountExceeded` | Adding these files would take this record past the maximum of {0} files. |
| `fileTotalExceeded` | Adding these files would exceed the total file size allowed for this record. |
| `fileOtherUploader` | These files were uploaded by someone else. |
| `rowChangesJson` | Send the changes as JSON. |
| `recordReadError` | The record could not be read with these values. |
| `submissionIdRequired` | A submission identifier is required. |
| `submissionValueConflict` | This submission was already used with different values. Reload the form. |
| `submissionRowConflict` | This submission was already used with different rows. Reload the page. |
| `fieldInvalidDefault` | The default value of this field is not valid. |
| `fieldKeyLocked` | This field cannot be changed once the record exists. |
| `fieldScopeLocked` | This field cannot be changed here. |
| `fieldUnknown` | This field is not part of the data source. |
| `sourceUnknownField` | '{0}' is not a field of the data source. |
| `rowObject` | Row values must be an object. |
| `rowOperation` | Each change is a create, an update or a delete. |
| `databaseUnavailable` | The database is not available right now. Try again in a moment. |
| `databaseTimeout` | The database did not answer in time. Try again in a moment. |
| `databaseRefusal` | The database refused this change. Check the values and try again. |
| `formSourceUnavailable` | This form's data source is not available. Try again later or ask an administrator. |
| `reportSignInNotice` | Sign in to use this report. |
| `reportOpenSetup` | Open database setup |
| `reportSetupNote` | Saved report views require database setup before they can be used. |
| `ownerNoContext` | This request has no context. |
| `ownerDenied` | You do not have access to {0}. |
| `ownerMissingBlock` | This page has no such {0} block. |
| `ownerParentUnavailable` | The parent record is unavailable. |
| `ownerMissing` | Place this {0} block inside a form or configure an owner resource. |
| `ownerSignIn` | Sign in as a member to use {0}. |
| `ownerSave` | Save the record before adding {0}. |
| `ownerOwn` | This {0} block names its own owner. |
| `ownerBeforeSave` | This {0} block uses its own owner resource; save that record before adding {1}. |
| `ownerUnknownResource` | The owner resource {0} is not registered. |
| `ownerUnknownRecord` | The owner record for {0} has not been saved yet. |
| `rowsDenied` | You do not have access to these rows. |
| `rowsNewFailed` | The form could not start a new record. |
| `rowsSaveFirst` | Save the record before adding rows. |
| `filesSaveFirst` | Save the record before adding files. |
| `rowsNoSource` | This Tabular form block names no data source or no link field. |
| `rowsChangeObject` | Each change must be an object. |
| `rowsCannotAdd` | This tabular form does not add rows. |
| `rowsCannotChange` | This tabular form does not change saved rows. |
| `rowsCannotDelete` | This tabular form does not delete rows. |
| `rowsUnknownColumn` | '{0}' is not a column of this tabular form. |
| `fieldChoicesUnavailable` | The choices for this field are not available. Reload the page and try again. |
| `spamRefused` | Verification failed, so the form was not submitted. Try again. |
| `spamUnavailable` | Submission verification is temporarily unavailable, so the form was not submitted. Try again in a few minutes. |
| `ownerFilesBlock` | Attachments |
| `ownerTheseFiles` | these files |
| `ownerFiles` | files |
| `ownerRowsBlock` | Tabular form |
| `ownerTheseRows` | these rows |
| `ownerRows` | rows |
| `ownerRecordNotFound` | The record {0} belong to was not found. |
| `paperAccessDenied` | Access denied |
| `paperMemberDenied` | This member account does not have access to the paper report. |
| `paperMemberSignIn` | Sign in with an Umbraco Member or backoffice User account permitted to use this report. |
| `paperDownloadSignIn` | Sign in to download this paper report. |
| `paperDataDenied` | This account cannot read the paper report's data. |
| `fileTypeRestricted` | Files of this type are not accepted here. Accepted: {0}. |
| `fileTypesDisjoint` | The allowed file types for the site and this block do not overlap, so no files can be uploaded here. |
| `fileExceedsBlockLimit` | The file is larger than the {0} this block accepts. |
| `fileAnonymousLimit` | The anonymous upload limit has been reached. |
| `fileStoredTotal` | This record's removed files still take up space, and there is no room for more. Ask an administrator to purge removed files. |
| `fileAddOnly` | You may add files here but not change the ones already there. |
| `fileReadOnly` | You may read these files but not change them. |
| `fileStorageNotSetUp` | File storage isn't set up on this site, so files can't be shown or added here yet. |
| `fileStorageUnavailable` | File storage isn't available right now. Please try again later. |
| `fileHiddenAccount` | a signed-in user |
| `fileAnonymousAccount` | anonymous |
| `fieldInvalidValue` | Invalid value. |
| `fileMegabytes` | {0} MB |
| `fileKilobytes` | {0} KB |
| `fileOneByte` | 1 byte |
| `fileBytes` | {0} bytes |
| `rowsSaveLimit` | Save at most {0} rows at a time. |
| `rowCreateRefused` | New rows are not accepted here. |
| `rowUpdateRefused` | Rows cannot be changed here. |
| `rowDeleteRefused` | Rows cannot be deleted here. |
| `rowsDisplayLimit` | The record has more than {0} rows here. Fewer rows are needed to display or save this record. |
| `fieldOversized` | The value of {0} is larger than a form can hold. |
| `fieldWholeNumber` | Enter a whole number. |
| `fieldIdentifier` | Enter a valid identifier. |
| `fieldDateBefore1753` | The date is before 1753, the earliest this column stores. |
| `fieldSmallDateRange` | The date is outside 1900 to 2079, the range this column stores. |
| `pickerAccountRequired` | Choose an account. |
| `pickerQueryLength` | Enter between 2 and 256 characters. |
| `pickerSelectionGone` | This selection is no longer available in this picker. |
| `reportTitle` | Report |
| `printRefresh` | Refresh the page before printing. |
| `printInvalidSettings` | Invalid print settings. |
| `printChooseSettings` | Choose a report, row scope, and supported paper size. |
| `printNotPaged` | This report is not paged. Choose all matching rows. |
| `printDestinationUnavailable` | This print destination is no longer available. |
| `printExportLimit` | This report exceeds the export limit. Narrow the filters and try again. |
| `printHtmlLimit` | This HTML document is too large. Narrow the filters and try again. |
| `printInvalidRequest` | Invalid print request. |
| `printExpired` | The print preview has expired. Generate a new preview. |
| `printDataChanged` | The report data changed. Generate a new preview before printing. |
| `printDestinationChanged` | The print destination changed. Generate a new preview. |
| `printAlreadySubmitted` | This preview has already been submitted. Check the printer before creating another print job. |
| `printResultUnsupported` | The print service returned an unsupported result. |
| `printMayHavePrinted` | The printer may have received this job. Check the printer or queue before submitting again. |
| `printSubmissionFailed` | The print job could not be submitted. Check the destination before trying again. |
| `printOutcomeUnknown` | The printer outcome is unknown. Check the printer or queue before submitting again. |
| `printDeliveryFailed` | The document could not be delivered. Generate a new preview to try again. |
| `printParameter` | {0}: {1} |
| `printPeriod` | {0} to {1} |
| `printDataThrough` | Data through {0} ({1}) |
