# Plan: pattern conditions and form actions

This plan covers the AppBlocks changes that remain from the RDAO Service Portal's form script (`form-ux.js`) and its **Take request** block (`rdaoTakeRequest`, `take-request.js`), and the block-condition half of the pattern comparison. It follows [Plan: pattern rules, site time zone and form conveniences](form-conveniences-and-time-zone.md), whose "Not in this plan" section lists these items. None depends on InteractiveReports.

- **Pattern conditions (Q1).** Block Visibility, Security and Read Only conditions gain **Matches pattern**, with the field rules' semantics and publishing checks.
- **Save shortcut (Q2).** Ctrl+S, or Cmd+S on a Mac, saves the form being edited.
- **Return to the previous page (Q3).** A form can send Cancel, and the visitor after a delete, back to the page they came from.
- **Use my details (Q4).** An account picker can offer a button that selects the signed-in visitor's own account.
- **Assign to me (Q5).** A new form block sets a field to the signed-in visitor's account key and saves the form.

AppBlocks keeps no backward compatibility before 1.0.0: no migrations, shims or fallbacks for older content.

## What the portal does today

| Portal code | Behaviour | Replaced by |
|---|---|---|
| `form-ux.js` keydown handler | Ctrl/Cmd+S submits the focused form, or the first visible one, through its visible, enabled Save button. Without one the browser's own shortcut runs. | Q2 |
| `form-ux.js` `updateStaffReturnLinks` | On a staff case form, Cancel and the form's return address point at **All requests** instead of the configured Return page. Staff reach a case from All requests or a report; requesters from **My requests**. | Q3 |
| `form-ux.js` `attachSelfFillButton`, `PortalPageContext` (`data-self-sid`) | On an intake form, **Use my details** asks the incumbent's people picker to select the signed-in person by SID (`app-form:select-account`). The picker's endpoint checks the person and fills, locks and announces the selection, as a choice in its search window would. | Q4 |
| `rdaoTakeRequest`, `TakeRequest.cshtml`, `take-request.js` | **Take this request** sets `assignedToAccountKey` to the signed-in staff member's account key (`staffAccountKey`, which the resource adds to the record) and saves the form at once. If the save is refused, the field goes back to its previous value. While the field already holds the visitor's key the button is disabled and reads **Assigned to you**. | Q5 |

The unsaved-changes prompt, Copy and Today, which `form-ux.js` also does, shipped in the previous plan.

## Not in this plan

- **Records that span several tables in one save.** Deferred.
- **InteractiveReports parameters** and their AppBlocks wiring.
- **The AppHost items** (schema by convention, members-only pages, site stylesheet and script pickers, the page-link card, saving people-picker selections to a table). They are in AppHost's `docs/design/site-conventions-and-people-records.md`. That plan also adds **Use my details** to AppHost's People picker, which Q4 makes possible.
- **The Cases plugin's** server-side case workflow.
- Pattern conditions in the browser. Block conditions are evaluated only on the server; nothing in the runtime reads them.

## Q1. Pattern conditions

### Behaviour

- **The comparison.** **Matches pattern** joins the three condition-type data types, after **Has a value**: `ApplicationVisibilityConditionType.xml`, `ApplicationSecurityConditionType.xml` and `ApplicationReadOnlyConditionType.xml` in `components/ConditionsDataTypeComponents/src/Schema/DataTypes/`.
- **What it compares.** The condition's **Item**, a page property or, inside a form, a form field, as the other item comparisons read it. The condition's **Value** is the pattern.
- **Matching.** The same rules as the field rule (P1 of the previous plan): the whole value must match, case-sensitively, tested as `\A(?:pattern)\z` under `RegexOptions.ECMAScript` with a 100 ms timeout. An empty value never matches.
- **A timeout** cannot be resolved. A Visibility or Security condition that cannot be resolved fails, so the block is hidden or omitted; a Read Only condition that cannot be resolved locks the block. This is how the lists already treat a missing item or an unknown visitor. (A field rule's timeout counts as no match, which fails its Validate rule. Both fail closed.)
- **Code.** The pattern code moves from `FieldCondition` (`src/AppBlocks.Forms/Forms/FieldRules.cs`) into `BlockConditions` (`src/AppBlocks.Blocks/Blocks/BlockConditions.cs`), the lower layer, which both now use:
  - `BlockConditions.IsComparison` includes **Matches pattern**, and `FieldCondition.IsComparison` becomes a plain call to it again.
  - `BlockConditions.PatternMatch(string value, string pattern)` returns `bool?`: null on a timeout. `BlockConditions.Compare` handles the comparison through it, treating null as false, which the field rule needs. `EvaluateAsync` calls `PatternMatch` itself for this comparison so that a timeout returns null.
  - `PatternProblem` and its construct scan move unchanged. AppBlocks.Blocks does not expose its internals to AppBlocks.Forms, so `PatternMatch`, `PatternProblem` and `MatchesPattern` become public, with entries appended to `src/AppBlocks.Blocks/PublicAPI.Unshipped.txt`.
  - `FieldCondition.MatchesPattern` becomes `BlockConditions.MatchesPattern`.

### What publishing refuses

`AppBlocksValidator.ValidateConditions` already treats every comparison `FieldCondition.IsComparison` accepts as an item comparison, so it already demands an item and checks a form field's name. For **Matches pattern** it also refuses:

- an empty **Value**: "Enter a pattern for the {label} comparison.";
- a pattern `PatternProblem` rejects, with its message ("The pattern for {item} is not valid." or "The pattern for {item} uses {construct}, which browsers do not read the same way."). The second message stays as it is even though block conditions never run in a browser, so one pattern behaves the same in a field rule and a condition.

`{label}` is Visibility, Security or Read Only, as in the existing messages.

### Files

| File | Change |
|---|---|
| The three condition-type data types (above) | Add **Matches pattern** after **Has a value**. |
| `src/AppBlocks.Blocks/Blocks/BlockConditions.cs` | The comparison, `PatternMatch`, `PatternProblem`, and the null-on-timeout path in `EvaluateAsync`. |
| `src/AppBlocks.Forms/Forms/FieldRules.cs` | Remove the moved code; delegate to `BlockConditions`. |
| `src/AppBlocks.Forms/Blocks/AppBlocksValidator.cs` | The two refusals. |
| `docs/business-rules.md` | One sentence in **Block Visibility and Security** after the item-comparison paragraph: **Matches pattern** reads its **Value** as a pattern, with the rules of the field-rule comparison (linked), and a pattern that runs out of time hides or locks the block. |
| Tests | `BlockConditionsTests`: a page property and a form field that match and do not match; an empty value; a timeout with a catastrophic pattern, once per list (Visibility hides, Security omits, Read Only locks). A validator test for the two refusals. `FieldRuleTests` keep passing unchanged. |
| Snapshots | `SchemaCheckTests` and `PackageSchemaTests` for the changed data types. |

## Q2. Save shortcut

### Behaviour

- **The keys.** Ctrl+S, or Cmd+S (`metaKey`), on any page with a form. No setting: every form gets it, as every portal form did.
- **Which form.** The form that holds the focused element; with focus outside every form, the first form that is displayed (`getClientRects().length > 0`), so a closed sidebar form is skipped.
- **What it does.** It finds that form's Save button (`[data-save]`) that is neither hidden nor disabled, prevents the browser's default, and calls `form.requestSubmit(save)`. That runs the form's ordinary submit path, its checks and its in-flight guard.
- **When it does nothing.** With no such form or no such button, as on a read-only form, a view-only form or while a save is in flight, the event is left alone and the browser's own Save dialog opens.

### Files

| File | Change |
|---|---|
| `src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/forms.js` | One document-level `keydown` listener, added once per page beside the existing listeners. |
| `docs/fields.md` | A short section, **Saving with the keyboard**, after **Copy and Today buttons**. |
| `tests/ui/form-conveniences.browser.test.mjs` | Ctrl+S saves the focused form; Cmd+S on a second form; nothing is prevented on a view-only form. |

## Q3. Return to the previous page

### Behaviour

- **The setting.** The **Form Interface** (`appFormInterface`) gains **Return to the previous page** (`returnToReferrer`, true/false, Configuration tab), beside **Return page**. Its key comes from `BlockDefinitionKeys.Key("appFormInterface:returnToReferrer")`.
- **What it changes.** When the browser reports a referring page (`document.referrer`) on the same origin, whose path and query differ from the form page's, the runtime uses that address wherever the form would use its Return page:
  - every Cancel link in the form (`[data-app-cancel]`, the default actions' and an **Form actions** block's);
  - the address the form goes to after a delete, or after a save that answers with no record (`form.dataset.return`).
- **Otherwise** the Return page applies, as now. That covers a visitor who opened the form from a bookmark, from another site, after a reload of the same page, or under a `Referrer-Policy` that withholds the address.
- **What it does not change.** **Return with created record key** still sends a new record to the Return page with its key. Sidebar forms close on Cancel as now; the setting has no effect on them.
- **Why in the browser.** The form page may be cached; the referrer is the visitor's own, so the server does not render it into the page.

### What publishing refuses

A Form Interface with both **Return to the previous page** and **Return with created record key** on: "Choose either Return to the previous page or Return with created record key." The two answer the same question differently.

### Files

| File | Change |
|---|---|
| `src/AppBlocks/Schema/ContentTypes/appforminterface.xml` | The property. |
| `src/AppBlocks.Forms/Forms/FormDefinition.cs` | `ReturnToReferrer`, read from the interface. |
| `src/AppBlocks/Forms/FormBlockPresenter.cs`, `src/AppBlocks/Views/Partials/ApplicationBlocks/Form.cshtml` | `data-return-to-referrer="true"` on the form when set. |
| `src/AppBlocks.Forms/Blocks/AppBlocksValidator.cs` | The refusal. |
| `forms.js` | At form start-up, when the attribute is present, check the referrer as above and rewrite the Cancel links' `href` and `form.dataset.return`. |
| Backoffice preview | None: the setting changes no rendered markup a preview shows. |
| `docs/business-rules.md` | One paragraph beside the text on the **Return page** ("A success without a record means …"). |
| Tests | Browser fixture: a same-origin referrer rewrites Cancel; a cross-origin one, the same page's address and an empty referrer leave the Return page. A validator test for the refusal. `SchemaCheckTests`, `PackageSchemaTests` and the definition-key baseline. |

## Q4. Use my details

### Behaviour

- **The setting.** The **Umbraco Account Picker** (`appUmbracoAccountPicker`) gains **Show a Use my details button** (`useMyDetails`, true/false, Configuration tab). AppHost adds the same property to its People picker (see its plan). Its key comes from `BlockDefinitionKeys.Key("appUmbracoAccountPicker:useMyDetails")`.
- **What it does.** The button selects the signed-in visitor's own account in the picker, exactly as choosing it in the search window would. The picker's endpoint resolves it within the picker's scope, the picker fills its name and mapped fields, locks them and announces the selection, and the server validates the identity again at save as it does for any changed selection. So the values come from the account source (the directory, for AppHost's picker), not from what the browser knows.
- **Whose account.** Each picker type says what the visitor's own key is in its scope, through a new virtual member on `AccountPickerBlock`: `string? OwnKey(DataSourceUser user)`, null by default.
  - The Umbraco Account Picker returns the member key (`user.Member?.Key`) when its account type is Members or Both, and null for Backoffice Users.
  - AppHost's People picker returns `user.Sid`.
- **The endpoint.** `GET …/account-picker/{page}/{block}?own=1` resolves `OwnKey` for the caller and answers as a `?key=` lookup does. It answers 422 "Your account is not available in this picker." when `OwnKey` is null or the provider does not resolve the key, and refuses `own` together with `s` or the key parameter (400). It requires the same edit rights as a search, since it can only be used to select.
- **When the button shows.** When the property is on, the visitor is signed in, and the picker is editable (the same test that enables **Find**). The button never carries the key: the server works it out from the session, so the page stays cacheable as it is now.
- **Text.** Button "Use my details". A failure is shown in the picker's existing status line, as a failed selection is now. English in `account-picker-text.js` (the picker's runtime strings), French in the component's `Localisation/fr.json`, rows in `docs/localisation.md`.

### Files

| File | Change |
|---|---|
| `components/PeoplePickerFormComponent/src/Schema/ContentTypes/appumbracoaccountpicker.xml` | The property. |
| `components/PeoplePickerFormComponent/src/AccountPickerBlock.cs` | `OwnKey`. |
| `components/PeoplePickerFormComponent/src/UmbracoAccountPickerBlock.cs` | Its override. |
| `components/PeoplePickerFormComponent/src/AccountPickerLookup.cs` | The `own` query. |
| `components/PeoplePickerFormComponent/src/AccountPickerPresenter.cs`, `Views/Partials/ApplicationBlocks/AccountPickerBody.cshtml` | Read the property; draw `<button type="button" data-use-my-details>` beside **Find**. |
| `account-picker.js` | The button asks the endpoint with `own=1` and applies the answer through the same code a key selection uses (split `select` into a request and an apply step). |
| `account-picker-text.js`, `Localisation/fr.json`, `docs/localisation.md` | The strings. |
| The component's `block-preview.js` | The button in the preview when the property is on. |
| `PublicAPI.Unshipped.txt` | `OwnKey` (appended). |
| `docs/business-rules.md` | One paragraph after "An account picker checks each selection against its accounts." |
| Tests | `AccountPickerHttpTests`: `own=1` for a member, for an account type with no own key (422), and with `s` (400). `components/PeoplePickerFormComponent/tests/ui/account-picker.browser.test.mjs`: the button selects and fills; it is absent on a read-only picker. Snapshots and the definition-key baseline. |

## Q5. Assign to me

### Behaviour

- **The block.** **Assign to me** (`appAssignToMe`) in BasicFormComponents, a form block with no value of its own, built like **Email link** (`EmailLinkBlock`): an `IAppBlockPlugin` with its own partial. Properties:
  - **Field** (`field`, the field-binding data type the field blocks use): the field to set, such as `assignedToAccountKey`;
  - **Label** (`label`, optional): the button text, by default "Assign to me";
  - the usual **Visibility**, **Security** and **Read Only** lists.
- **What it does.** It sets the bound field's control to the signed-in visitor's account key (`DataSourceUser.Key`, which `:USER_KEY` binds), dispatches `input` and `change`, and saves the form at once through its ordinary submit path. If the save is refused, the field goes back to the value it held before and dispatches `input` and `change` again; the form shows the refusal as usual. This is the portal's **Take this request**: one click claims the case.
- **States.**
  - While the field holds the visitor's key, the button is disabled and reads "Assigned to you".
  - It is hidden for an anonymous visitor, when the form cannot be saved (no visible, enabled Save button), and when the field's control is read-only, disabled or locked by a rule.
- **Where the key comes from.** The partial resolves the visitor (`IDataSourceUserResolver`) and writes the key on the button (`data-account-key`), so the page is kept out of shared caches (`KeepOutOfCaches`) wherever the block renders for a signed-in visitor. The key is the visitor's own. The server checks the saved value as it checks any other: a form class or data source decides whether the visitor may set it, as the portal's case resource does with its staff list.
- **Code.** The click handler lives in `forms.js`, beside the save it calls, so it can restore the value when that save is refused without watching the error list.

### What publishing refuses

Through `ValidateForm`, as Email link does:

- no **Field**: "Choose the field Assign to me sets.";
- a **Field** that no editable field block on this form binds, or that the form's resource does not have as a writable text field: "Assign to me sets {field}, which needs an editable text field block on this form." The block writes into that block's control, so it must be there; it may be hidden.

### Files

| File | Change |
|---|---|
| `components/BasicFormComponents/src/Schema/ContentTypes/appassigntome.xml` (new) | The element type. Its key and property keys come from `BlockDefinitionKeys`. |
| `components/BasicFormComponents/src/BasicFieldBlock.cs` (beside `EmailLinkBlock`) and `BasicFormComponentsExtensions.cs` | `AssignToMeBlock` and its registration. Its alias constant joins `BlockDefinitionKeys` beside `EmailLinkAlias`. |
| `components/BasicFormComponents/src/Views/Partials/ApplicationBlocks/AssignToMe.cshtml` (new) | The button. |
| `forms.js`, `runtime.css` | The handler; the button uses the form's existing button styles. |
| `runtime-text.js`, the core `Localisation/fr.json`, `docs/localisation.md` | "Assign to me", "Assigned to you". |
| `components/BasicFormComponents/src/wwwroot/App_Plugins/AppBlocks.BasicFormComponents/block-preview.js` | A preview that shows the button and its field. |
| The Forms container grid | Allow the block where Email link is allowed. |
| `docs/fields.md` | A short section with the portal's example: a Processor select bound to `assignedToAccountKey`, and an Assign to me block on the same field. |
| Tests | `BasicFieldRenderingTests` (or the pack's rendering tests): the button carries the key only for a signed-in visitor and the response is not cacheable. Validator tests for both refusals. A browser fixture: the click sets the field and saves; a refused save restores the value; the "Assigned to you" state; hidden on a read-only field. `SchemaCheckTests`, `PackageSchemaTests` and the definition-key baseline. |

## Order and checks

1. Q1, Q2, Q3, Q4, Q5. Each is one commit on `claude/fervent-bardeen-y7e9a2`.
2. Q4 lands before AppHost's People picker change, which overrides `OwnKey`.
3. Before each commit:
   - `dotnet build AppBlocks.slnx --no-incremental` for RS0016 and RS0017;
   - the affected test projects with `--filter-not-trait Category=Site`, and the site tests of the changed components;
   - the changed browser fixtures under `tests/ui` and the component's own, one at a time;
   - `node --test tests/js` when a runtime module changed.
4. This container has no PowerShell, so the named projects replace `tests/test-changed.ps1`. LocalDB is not available, so SQL Server suites are not run.

## Decisions for the owner

These change what visitors see, so they need the owner's word before implementation. Each has a recommendation.

1. **Assign to me saves at once.** Recommended, as the portal's button does: claiming a case is one action. The alternative, setting the field and leaving the visitor to press Save, is simpler but changes how staff work.
2. **Use my details selects the visitor's own account through the picker**, so the details come from the directory and are checked again at save. Recommended, as the portal does. The alternative, copying the visitor's account name and email into chosen fields, would not fill directory-only values such as the service number and unit.
3. **Return to the previous page uses the browser's referrer**, falling back to the Return page. Recommended. It covers the portal's staff and requester paths without naming either list.
