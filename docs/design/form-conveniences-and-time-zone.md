# Plan: pattern rules, site time zone and form conveniences

This plan covers three AppBlocks changes that the RDAO Service Portal needs in order to drop its own form scripts and most of its time code. None depends on InteractiveReports. The owner approved the direction on 2026-12-10:

- **Pattern rules (P1).** Field rules gain a comparison that matches a value against a pattern.
- **Site time zone (P2).** An optional time zone, settable in the backoffice. Without it, AppBlocks behaves as it does today.
- **Form conveniences (P3).** An unsaved-changes prompt that a form can opt out of, a Copy button that any text-valued field can opt into, and a Today button on date fields.

AppBlocks keeps no backward compatibility before 1.0.0: no migrations or fallbacks for older content.

## Not in this plan

- **The Cases plugin** (reference numbers, status history, assignment, conversation, deletion). It gets its own design and a new repository. Until it exists, the portal keeps the server-side parts of `OfficeTime` (`CaseWorkflow.cs`, `ServiceCaseResource.cs`, `RequestEvents.cs`), which format times as text on the server.
- **Records that span several tables in one save.** This is deferred until after this plan.
- **InteractiveReports parameters** and their AppBlocks wiring. That is a separate plan in the InteractiveReports repository.
- **Other form conveniences:** a Ctrl+S save shortcut, "Use my details", "Assign to me", and Cancel returning to the referring page.
- **AppHost changes:** schema by convention, members-only pages, site stylesheet and script pickers, the page-link card, and storing people-picker selections.
- **Pattern comparisons in block Visibility, Security and Read Only conditions.**

## P1. Pattern rules

### Behaviour

- **The comparison.** A new comparison, **Matches pattern**, joins the **AppBlocks: Field comparison** data type (`src/AppBlocks/Schema/DataTypes/ruleOperator.xml`), after **Is at most**. The block condition data types do not change, and publishing refuses the comparison in a Visibility, Security or Read Only condition (`AppBlocksValidator` checks those with `BlockConditions.IsComparison`), as content imported or sent through the API could carry one.
- **How the pattern is written.** It is the condition's **Value**, and it must match the whole value. Matching is case-sensitive.
  - The server tests `\A(?:pattern)\z`, with `RegexOptions.ECMAScript`, a 100 ms match timeout, and the static `Regex.IsMatch`, whose cache holds compiled patterns.
  - `\z` is required because `$` in .NET also matches before a final newline, so a text area value `"1234\n"` would otherwise pass `\d{4}`.
  - The browser tests `new RegExp("^(?:" + pattern + ")$")` with no flags. Without the `m` flag, `$` in JavaScript matches only at the end.
- **Values it compares.** It compares the value's text form whatever the field's kind. An empty value never matches. A **Validate** rule already skips empty fields, so an optional field with a pattern stays optional.
- **A server timeout** counts as no match, so the field fails its Validate rule. In the browser, an invalid pattern counts as no match.

### What publishing refuses

Publishing refuses, through `FieldRule.Problems`, a **Matches pattern** condition that:

- has no fixed value: "Enter a pattern for {field}.";
- has a comparison field: "A pattern compares with a fixed value, not another field.";
- does not compile, alone and wrapped, under `RegexOptions.ECMAScript`. Compiling it alone catches patterns such as `a)|(b` that escape the wrapper. Message: "The pattern for {field} is not valid.";
- uses a construct JavaScript reads differently or rejects. Message: "The pattern for {field} uses {construct}, which browsers do not read the same way."

  The check walks the pattern from left to right:
  - After a backslash, it looks at the next character as an escape and skips it. `\\A` is a literal backslash and `A`, not `\A`.
  - Inside a character class `[...]`, it ignores everything up to the closing `]`. An escaped `]` does not close the class.
  
  Outside a class, it refuses:
  - an unescaped `(?` followed by anything other than `:`, `=`, `!`, `<=` or `<!`. This catches inline options `(?i)`, atomic groups `(?>`, named groups `(?<name>` and conditionals. An escaped `\(` followed by `?`, as in `\(?[0-9]{3}\)?`, is a literal parenthesis made optional and is accepted;
  - the escapes `\A`, `\z`, `\Z`, `\G`, `\p`, `\P` and `\k`;
  - the escapes `\e` and `\a`, which are escape and bell in .NET and plain letters in a browser, and the numbered backreferences `\1` to `\9`, which the two resolve differently. These three are refused inside a class too.

`.` and `\s` can still differ between the two on line separators and unusual spaces, and `\w` and `\b` on `İ`. `docs/business-rules.md` says so and recommends explicit classes such as `[0-9]` and `[ ]`.

### Files

| File | Change |
|---|---|
| `src/AppBlocks/Schema/DataTypes/ruleOperator.xml` | Add the item. |
| `src/AppBlocks.Forms/Forms/FieldRules.cs` | In `FieldCondition`: `IsComparison` accepts the new comparison, and `Compare` handles it before delegating to `BlockConditions.Compare`. In `Problems`: the checks above. |
| `src/AppBlocks/wwwroot/App_Plugins/ApplicationBlocks/field-rules.js` | `matchesCondition` handles the comparison. |
| `docs/business-rules.md` | One bullet under **Conditional field rules**, with the four-digit example `[0-9]{4}` and the note on `.` and `\s`. |
| `tests/shared/field-patterns.json` (new) | One table of `{ pattern, value, matches }` rows. Both `FieldRuleTests` and `tests/js/field-patterns.test.mjs` read it, so the two engines are checked against the same rows. The rows cover a trailing newline, an anchor escape attempt, an empty value, Unicode text, and the accepted patterns `\(?[0-9]{3}\)?` and `[(?]`. |
| `tests/AppBlocks.Forms.Tests/FieldRuleTests.cs` | The shared table, each publishing problem, and a server timeout using a catastrophic pattern. |
| `tests/js/field-patterns.test.mjs` (new) | The shared table against `field-rules.js`, and an invalid pattern counting as no match. A Node test, as the runtime's other unit tests are, rather than a browser fixture. |
| Schema snapshots | Regenerated as `SchemaCheckTests` describes. |

## P2. Site time zone

### The setting

- **What it is.** `AppBlocks:TimeZone` holds an IANA zone id, such as `America/Edmonton`. With no value, nothing changes anywhere.
- **Where it is set.** Either in configuration, or on a backoffice screen, **Settings → AppBlocks → Time zone**. The screen stores the value in `App_Data/AppBlocks/site.json`, beside the other settings files. A configured value wins: the screen then shows it as read-only and says so, as the anti-spam screen does for configured keys.
- **Several web servers.** Like the other settings files, `site.json` belongs to one server. A site with several servers sets the zone in configuration. The settings guide says so.
- **Validation.** A value must be an id in the IANA list (`TimeZoneInfo.TryConvertIanaIdToWindowsId` succeeds), must be found by `TimeZoneInfo.FindSystemTimeZoneById` and must have an IANA id (`HasIanaId`). The first check refuses names that .NET on Linux finds in its time zone files but browsers do not know, such as `localtime`, `posixrules` and `Factory`, and directory names such as `America`, before the file system is touched. The screen refuses any other value. A configured value that fails stops startup with a message that names the setting. A `site.json` that is not valid JSON sets no zone.
- **Code.** One small options-and-store pair (`src/AppBlocks.Abstractions/SiteTimeZone.cs`), following `plugins/AntiSpam/src/AntiSpamSettings.cs`. It sits in Abstractions, the lowest layer, because the page assets (AppBlocks.Blocks), the Documents and Interactive Reports plugins and the Cases package all read it; the core registers it and maps the screen's controller (`src/AppBlocks/Management/TimeZoneSettingsController.cs`). The class is `AurorisNet.AppBlocks.SiteTimeZoneStore`, a singleton. Readers use `TimeZoneInfo? SiteTimeZone`; the screen also uses `IsConfigured` and `SaveAsync`, and `Find` validates an id.

### What it changes when set

Pages with blocks carry `<meta name="appblocks-time-zone" content="America/Edmonton">`, beside `appblocks-api-root`. The browser modules read it once.

1. **Date and time inputs** in forms and Tabular rows show and accept wall time in the site zone, not the browser's.
   - `toLocalInput` and `fromLocalInput` in `runtime-controls.js` convert through `Intl.DateTimeFormat` with that zone, using the same offset algorithm as the InteractiveReports parameters specification (section 2 of `PARAMETERS.md`).
   - A wall time that does not exist moves forward by the length of the gap: 02:17 in a one-hour spring-forward gap becomes 03:17. A repeated wall time takes the earlier instant. Both rules assume a one-hour change, which holds for the zones the tests use.
   - Each such input in a form shows the zone's id after the control, so a reader elsewhere knows which clock it is. A Tabular block names it once, in the column's header. The id is shown as the site stores it, not as the browser's canonical name for it.
2. **Date-time text** follows the site zone. `dateTimeText` in `runtime-text.js` passes `timeZone` to `toLocaleString`. This covers:
   - Tabular read-only cells (`tabular.js`);
   - attachment upload times (`attachments.js`);
   - a Display value bound to a date-time field, with or without a link. Today it shows the stored ISO text as it is (`forms.js` `display` writes the raw value). After this change it shows `dateTimeText` of the value. The field's kind comes from the form contract. A link's address keeps the stored value.
3. **The Today button** (P3) uses today's date in the site zone.
4. **Documents and report printing** use the site zone where they now use `DocumentRenderOptions.ServerTimeZone`, unless a document names its own zone. They take `SiteTimeZoneStore` as a required dependency, since `AddAppBlocks` always registers it.

A fix that belongs here whether or not the zone is set: `tabular.js` `read` gains the unchanged-value guard that `forms.js` already has (line 37). Without it, a repeated wall time shifts an hour on save.

### What it does not change

- The data source **Date-times** conventions, `:NOW` and `:NOW_UTC`.
- Date fields and time fields, which hold no instant.
- The backoffice's own date pickers.

### Tests

- The meta tag appears only when the zone is set.
- Conversions and `dateTimeText`: an ordinary day, the spring-forward gap and the autumn repeat, with the browser test's own zone set to a different one.
- A Tabular datetime cell saved unchanged across an autumn repeat keeps its instant.
- The screen: saving, a refused id (a Windows id, `localtime` and `America` included), a malformed `site.json`, and the read-only state under configuration.
- The document zone with and without the setting.
- Settings documentation: `docs/site-integration.md` settings table, `appsettings-schema.AppBlocks.json` and `SettingsSchemaTests`.

## P3. Form conveniences

### Unsaved-changes prompt (on by default, opt out per form)

- **The opt-out.** The **Form** block (`appForm`) gains **Don't warn about unsaved changes** (`skipUnsavedWarning`, true/false, Configuration tab). Its key comes from `BlockDefinitionKeys.Key("appForm:skipUnsavedWarning")`.
- **The baseline.** Each form keeps a snapshot of its values, the same values a save would send. The snapshot is taken when the form raises `app-form:loaded`, after defaults and prefills are applied, and again after each successful save.
- **Which changes count.**
  - The form is changed when its current values differ from the snapshot. Typing a value back to the original clears it.
  - The comparison is of values, so a control that sets a value in code counts, such as the people picker.
  - Unsaved row edits in a Tabular block inside the form count, rows added or marked for deletion among them. Adding and marking a row are clicks, so the Tabular block dispatches a bubbling `change` for each.
  - Files uploaded to a record not yet saved count. Files on a saved record are stored as they upload, so they do not. The Attachments block dispatches a bubbling `change` when files are added and when one is uploaded to a record not yet saved.
- **When it warns.** The page adds a `beforeunload` listener at the first `input` or `change` event in a warning form after a snapshot. It removes it after a snapshot that leaves nothing unsaved: a save that keeps the record but refuses its rows keeps the listener. It also removes it before a save or delete navigates away, and when the form is unmounted. Leaving or reloading the page while the form is changed then prompts. That includes following a link, Cancel links among them, since they navigate.
- **When it does not warn.** While a save or delete is in flight. On a read-only form. On a form the visitor cannot write.
- **Sidebars.** A sidebar form counts while it is open. Closing the sidebar discards its changes, as it does now.
- **Code.** In `forms.js`, beside the existing save flow. `form-coordination.js` already tracks the in-flight request. No new module.
- **Refreshing.** A script that changes the record through another endpoint dispatches `app-form:refresh` on the document. A form that shows a saved record and has no unsaved edits by the same comparison, whether or not it warns, reads its record again with its own load. A form with edits is left alone and catches up at its next save. `docs/site-integration.md` documents the event.

### Copy button (opt in per field)

- **Which fields get it.** These field blocks gain **Show a Copy button** (`copyButton`, true/false, Configuration tab):
  - BasicFormComponents: `appText`, `appTextArea`, `appNumber`, `appDate`, `appTime`, `appDateTime` and `appColor`. Not `appEmailLink`, which composes an email and holds no value to copy;
  - BasicListFormComponents: `appSelect`, `appSearchSelect` and `appShuttle`;
  - the Display value (`appDisplay`).
  
  Checkboxes, attachments, Tabular blocks and account pickers do not get it.
- **Code.** Its alias goes in `AppBlockField.cs` beside `hidden` and `width`, and the shared frame (`Block.cshtml`) draws the button in one row with the control (`.app-field-control`), styled as the form's secondary buttons.
- **What it copies,** through `navigator.clipboard.writeText`, as the control shows it:
  - for a list field, the selected labels joined by ", ", leaving out the empty choice that shows a placeholder;
  - for a Display value with a link, its text;
  - for a date, time or date-and-time field, the stored form, such as `2026-12-10`, which is unambiguous wherever it is pasted.
  
  An empty value copies nothing and leaves the clipboard as it was. The message is cleared before each copy, so a second copy is announced again.
- **When the clipboard is absent** (`navigator.clipboard` undefined, as on a plain-HTTP intranet page), the button is not drawn.
- **What the reader sees.** The button's accessible name is "Copy {label}". After copying, a polite live region says "Copied."
- **Field states.** It works on editable, read-only and disabled fields. It never changes the value or the form's changed state.
- **Text.** English strings go in `runtime-text.js`, French in `Localisation/fr.json`, rows in `docs/localisation.md`.

### Today button (on by default on date fields, opt out per field)

- **The opt-out.** `appDate` gains **Hide Today button** (`hideTodayButton`, true/false, Configuration tab). The RDAO intake forms will set it, since the portal shows Today only on staff case forms.
- **When it shows.** Beside an editable date field, in one row with the control (`BasicField.cshtml`). A read-only, disabled or rule-locked field has no Today button.
- **What it does.** It sets the field to today, in the site zone when one is set and otherwise in the browser's. It dispatches `input` and `change`, so field rules run and the form counts the change.
- **Accessibility and text.** Its accessible name is "Today: {label}". Text goes in the same localisation files as the Copy button's.
- **Tabular rows** do not get it in this plan.

### Files for P3

| File | Change |
|---|---|
| `src/AppBlocks/Schema/ContentTypes/appform.xml` | The opt-out property. |
| The element types listed above, in their components' `Schema/ContentTypes/` | `copyButton`, and `hideTodayButton` on `appDate`. |
| `AppBlockField.cs` | The `copyButton` alias. |
| `Block.cshtml` | The shared frame. |
| `forms.js`, `runtime-controls.js`, `runtime.css` | The prompt, the buttons and their styles. |
| The packs' `block-preview.js` | Previews of both buttons. |
| Localisation files | The strings above. |
| `docs/fields.md`, `docs/business-rules.md` | One paragraph each. |
| Tests | `tests/ui/form-conveniences.browser.test.mjs` for Copy, Today, the prompt and refreshing, with the browser's own zone set apart from the site's, and `BasicFieldRenderingTests` for the markup, including the rows, **Hide Today button**, a read-only date field and the Form block's opt-out. Tabular gains `changed()` and Attachments `unsaved()` on their form contracts (`contracts.js`), which the prompt asks without running any checks. |
| Snapshots and baselines | `SchemaCheckTests`, `PackageSchemaTests` and the definition-key baseline. |

## Order and checks

1. P1, then P2, then P3. P3's Today button reads P2's zone.
2. Each part is one commit on `claude/fervent-bardeen-y7e9a2`.
3. Before each commit:
   - `dotnet build AppBlocks.slnx`;
   - the affected test projects with `--filter-not-trait Category=Site`, and the site tests of the changed components;
   - the changed browser fixtures under `tests/ui`.
4. This container has no PowerShell, so the `tests/test-changed.ps1` helper is replaced by the named projects.
5. LocalDB is not available here, so SQL Server suites are not run. The pull request says so.
