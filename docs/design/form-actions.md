# Plan: save shortcut, return address and Use my details

This plan covers the AppBlocks changes that remain from the RDAO Service Portal's form script (`form-ux.js`). It follows [Plan: pattern rules, site time zone and form conveniences](form-conveniences-and-time-zone.md), whose "Not in this plan" section lists these items. None depends on InteractiveReports. The owner approved the scope on 2026-12-10, after a review:

- **Save shortcut (Q2).** Ctrl+S, or Cmd+S on a Mac, saves the form being edited.
- **Return address (Q3).** A form page honours a same-site `return` query parameter for Cancel and for where the visitor goes after a delete. A report's links to a form page carry it.
- **Use my details (Q4).** An account picker can offer a button that selects the signed-in visitor's own account.

The items keep the letters they had in the first draft. AppBlocks keeps no backward compatibility before 1.0.0: no migrations, shims or fallbacks for older content.

## What the portal does today

| Portal code | Behaviour | Replaced by |
|---|---|---|
| `form-ux.js` keydown handler | Ctrl/Cmd+S submits the focused form, or the first visible one, through its visible, enabled Save button. Without one the browser's own shortcut runs. | Q2 |
| `form-ux.js` `updateStaffReturnLinks` | On a staff case form, Cancel and the form's return address point at **All requests** instead of the configured Return page. Staff reach a case from All requests or a report; requesters from **My requests**. | Q3 |
| `form-ux.js` `attachSelfFillButton`, `PortalPageContext` (`data-self-sid`) | On an intake form, **Use my details** asks the incumbent's people picker to select the signed-in person by SID (`app-form:select-account`). The picker's endpoint checks the person and fills, locks and announces the selection, as a choice in its search window would. | Q4 |

The unsaved-changes prompt, Copy and Today, which `form-ux.js` also does, shipped in the previous plan.

## Not in this plan

- **Pattern comparisons in block conditions.** Dropped: the portal needs none. Publishing already refuses **Matches pattern** in a Visibility, Security or Read Only condition (`AppBlocksValidator` checks those with `BlockConditions.IsComparison`).
- **Assign to me.** Dropped: under the Cases plugin the assignee is no longer a form field, so a form block cannot claim a case. One-click claiming, if staff want it, belongs in the Cases panel.
- **Records that span several tables in one save.** Deferred.
- **InteractiveReports parameters** and their AppBlocks wiring.
- **The AppHost items** (schema by convention, members-only pages, the page-link card, saving people-picker selections to a table). They are in AppHost's `docs/design/site-conventions-and-people-records.md`. That plan also adds **Use my details** to AppHost's People picker, which Q4 makes possible.
- **The Cases plugin's** server-side case workflow.

## Q2. Save shortcut

### Behaviour

- **The keys.** Ctrl+S, or Cmd+S (`metaKey`), on any page with a form. No setting: every form gets it, as every portal form did.
- **Which form.** The form that holds the focused element; with focus outside every form, the first form that is displayed (`getClientRects().length > 0`), so a closed sidebar form is skipped.
- **What it does.** It finds that form's Save button (`[data-save]`) that is not hidden. When the button is enabled, it prevents the browser's default, moves focus to the button and calls `form.requestSubmit(save)`, as a click on Save would. Moving focus first lets a control that commits its value when it loses focus, such as a Searchable select with free text, commit it before the form reads its values. The submit runs the form's ordinary path, its checks and its in-flight guard.
- **While a save is under way** the Save button sits in the disabled fieldset. The shortcut then prevents the default and does nothing, so the browser's own Save dialog does not open over a form that is saving.
- **When it does nothing.** With no such form, or no visible Save button, as on a view-only form or one the visitor cannot write, the event is left alone and the browser's own Save dialog opens.

### Files

| File | Change |
|---|---|
| `src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/forms.js` | One document-level `keydown` listener, added once per page. |
| `docs/fields.md` | A short section, **Saving with the keyboard**, after **Copy and Today buttons**. |
| `tests/ui/form-conveniences.browser.test.mjs` | Ctrl+S saves the focused form; Cmd+S with focus outside the form saves the displayed one; typed free text in a Searchable select is saved; nothing is prevented on a view-only form; a second Ctrl+S while the save is under way is prevented and sends nothing. |

## Q3. Return address

### Behaviour

- **The parameter.** A form page's address may carry `return`, such as `/staff/case/?id=42&return=/staff/all-requests/`. No setting: every form that is not a sidebar honours it.
- **Which values count.** A same-site path: it starts with one `/`, not `//` or `/\`, and resolves to the page's own origin. Anything else is ignored, so the parameter cannot send a visitor to another site.
- **What it changes.** When the value counts, the runtime uses it instead of the form's Return page:
  - for every Cancel link in the form (`[data-app-cancel]`, the default actions' and a **Form actions** block's);
  - after a delete, and after a save that answers with no record.
- **What it does not change.** **Return with created record key** still sends a new record to the Return page with its key, so an intake form still lands on the case page. A sidebar form closes on Cancel as now and ignores the parameter.
- **It survives** sign-in and reload: the form keeps the page's query when it writes a saved record's key on the address, and a reload keeps the address.
- **The unsaved-changes prompt.** Cancel is a link, so following it with unsaved changes asks first. Leaving after a delete or a save with no record does not.
- **Why in the browser.** The parameter is the visitor's own, so the server does not render it into the page. The runtime rewrites the links when the form starts; before that they point at the Return page.

### Where the parameter comes from

An **Interactive Report** block's **Open** link and **Create** button to a form on another page carry `return` set to the report page's own path and query. A list of cases on **All requests** then returns staff to All requests, filtered as they left it, and **My requests** returns requesters to My requests. Links to a form on the same page, sidebars among them, do not carry it. Any other link, such as a menu entry or a card, can carry it by hand.

The address is the path the page is served at, with its path base. A report page reached with its own `return` passes it on inside the new one, so a chain of pages unwinds one step at a time.

### Files

| File | Change |
|---|---|
| `forms.js` | At form start-up, read and check `return`; rewrite the Cancel links' `href`; use it after a delete or a save with no record. The post-create redirect keeps reading `form.dataset.return`. |
| `plugins/InteractiveReports/src/InteractiveReportsFormComponent/Blocks/ReportFormTarget.cs`, `PublishedReportBlocks.cs` | `Url` adds `return` for a target on another page. |
| `docs/business-rules.md` | One paragraph after the text on the **Return page** ("A success without a record means …"). |
| `docs/interactive-reports.md` | One sentence in **Linking a report to a form**. |
| Tests | Browser fixture: a same-site `return` rewrites Cancel and is where a delete goes; `//other.example/`, `/\other.example`, `https://other.example/` and an absent parameter leave the Return page; Cancel with unsaved changes asks, leaving after a delete does not; a sidebar ignores it. A report-block test: the Open link to another page carries the report page's address, one to the same page does not. |

## Q4. Use my details

### Behaviour

- **The setting.** The **Umbraco Account Picker** (`appUmbracoAccountPicker`) gains **Show a Use my details button** (`useMyDetails`, true/false, Configuration tab). Its key comes from `BlockDefinitionKeys.Key("appUmbracoAccountPicker:useMyDetails")`. `AccountPickerSettings.UseMyDetails` carries it, so each picker type reads it with its other settings. AppHost adds the same property to its People picker (see its plan).
- **What it does.** The button selects the signed-in visitor's own account in the picker, exactly as choosing it in the search window would. The picker's endpoint resolves it within the picker's scope, the picker fills its name and mapped fields, dispatches `input` and `change` on each, locks them and announces the selection, and the server validates the identity again at save as it does for any changed selection. So the values come from the account source (the directory, for AppHost's picker), not from what the browser knows.
- **Whose account.** Each picker type says what the visitor's own key is in its scope, through a new virtual member on its settings, beside `Permits`: `string? AccountPickerSettings.OwnKey(DataSourceUser user)`, null by default.
  - The Umbraco Account Picker's settings return the member key (`user.Member?.Key`) when its account type is Members or Both, and null for Backoffice Users.
  - AppHost's People picker settings return `user.Sid`.
- **The endpoint.** `GET …/account-picker/{page}/{block}?own=1` resolves `OwnKey` for the caller and answers as a key lookup does. It answers 422 "Your account is not available in this picker." when `OwnKey` is null or the provider does not resolve the key. It refuses `own` together with `s` or the key parameter, and on a picker without the setting (400). It requires the same edit rights as a search, since it can only be used to select.
- **When the button shows.** Per block: when the property is on, the visitor is signed in, and the picker is editable (the same test that enables **Find**), on a new record and on a saved one alike. The portal shows it only on intake by leaving the option off on its case-page pickers. A member with no key in the picker's scope, such as one without a directory SID, sees the button and gets the 422 message in the status line.
- **The key stays on the server.** The button never carries the key: the server works it out from the session, so the page stays cacheable as it is now.
- **Look.** It sits after **Find** in the picker's row, in the picker's outlined secondary style, as Find does.
- **Text.** Button "Use my details"; the 422 message as the status line's text. English in `account-picker-text.js` (the picker's runtime strings), French in the component's `Localisation/fr.json`, rows in `docs/localisation.md`.

### Files

| File | Change |
|---|---|
| `plugins/AccountPickers/src/Schema/ContentTypes/appumbracoaccountpicker.xml` | The property. |
| `plugins/AccountPickers/src/PeoplePickerFormComponent/AccountPickerBlock.cs` | `UseMyDetails` and `OwnKey` on `AccountPickerSettings`. |
| `plugins/AccountPickers/src/PeoplePickerFormComponent/UmbracoAccountPickerBlock.cs` | Reads the property; the settings' `OwnKey`. |
| `plugins/AccountPickers/src/PeoplePickerFormComponent/AccountPickerLookup.cs` | The `own` query. |
| `plugins/AccountPickers/src/PeoplePickerFormComponent/AccountPickerPresenter.cs`, `Views/Partials/ApplicationBlocks/AccountPickerBody.cshtml` | Draw `<button type="button" data-use-my-details>` after **Find** for a signed-in visitor. |
| `account-picker.js` | The button asks the endpoint with `own=1` and applies the answer through the same code a key selection uses (`select` split into a request and an apply step); it is hidden while the picker is not editable. |
| `account-picker-text.js`, `Localisation/fr.json`, `docs/localisation.md` | The strings. |
| The component's `block-preview-entrypoint.js` | The button in the preview when the property is on. |
| `PublicAPI.Unshipped.txt` | `UseMyDetails` and `OwnKey` (appended). |
| `docs/business-rules.md` | One paragraph after "An account picker checks each selection against its accounts." |
| Tests | `AccountPickerHttpTests`: `own=1` for a member, for a Backoffice Users picker (422), with `s` (400) and on a picker without the setting (400); the button is drawn only with the setting on and for a signed-in visitor. `components/PeoplePickerFormComponent/tests/ui/account-picker.browser.test.mjs`: the button selects, fills and counts as an unsaved change; a 422 shows the message; it is hidden on a read-only picker. Snapshots and the definition-key baseline. |

## Order and checks

1. Q2, Q3, Q4. Each is one commit on `claude/fervent-bardeen-y7e9a2`.
2. Q4 lands before AppHost's People picker change, which overrides `OwnKey`.
3. Before each commit:
   - `dotnet build AppBlocks.slnx --no-incremental` for RS0016 and RS0017;
   - the affected test projects with `--filter-not-trait Category=Site`, and the site tests of the changed components;
   - the changed browser fixtures under `tests/ui` and the component's own, one at a time;
   - `node --test tests/js` when a runtime module changed.
4. This container has no PowerShell, so the named projects replace `tests/test-changed.ps1`. LocalDB is not available, so SQL Server suites are not run.

## Decisions

The owner decided on 2026-12-10, adopting the review's recommendations:

1. **Return address.** An explicit `return` parameter that list links carry, not the browser's referrer. A referrer would send a requester back to the blank intake form after the post-create hop. No Form Interface setting and no publishing refusal.
2. **Use my details selects through the picker**, so the details come from the directory and are checked again at save. `OwnKey` is on the picker's settings, which know its scope.
3. **Pattern conditions and Assign to me are dropped** (see "Not in this plan").
