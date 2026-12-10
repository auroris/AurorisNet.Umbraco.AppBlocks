# Form fields

Place a field inside a form and bind it to a field exposed by its form class or published data source. The settings below use the labels editors see in Umbraco. Aliases identify the same settings in code.

## Text box (`appText`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the value as a hidden field, for example a foreign key. Validate values that must be trusted in the form class or data source. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Show a Copy button | `copyButton` | Shows a Copy button beside the field, which copies its value. See [Copy and Today buttons](#copy-and-today-buttons). |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Text area (`appTextArea`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the value as a hidden field, for example a foreign key. Validate values that must be trusted in the form class or data source. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Show a Copy button | `copyButton` | Shows a Copy button beside the field, which copies its value. See [Copy and Today buttons](#copy-and-today-buttons). |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Number (`appNumber`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the value as a hidden field, for example a foreign key. Validate values that must be trusted in the form class or data source. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Show a Copy button | `copyButton` | Shows a Copy button beside the field, which copies its value. See [Copy and Today buttons](#copy-and-today-buttons). |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Date (`appDate`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the value as a hidden field, for example a foreign key. Validate values that must be trusted in the form class or data source. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Show a Copy button | `copyButton` | Shows a Copy button beside the field, which copies its value. See [Copy and Today buttons](#copy-and-today-buttons). |
| Hide Today button | `hideTodayButton` | Leaves out the Today button an editable date field otherwise has. |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Checkbox (`appCheckbox`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the value as a hidden field, for example a foreign key. Validate values that must be trusted in the form class or data source. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Select (`appSelect`)

The placeholder appears as the select's empty choice.

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the value as a hidden field, for example a foreign key. Validate values that must be trusted in the form class or data source. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| List of values | `listOfValues` | Optional published list. When empty, use the choices supplied by the form class or data source. |
| Show a Copy button | `copyButton` | Shows a Copy button beside the field, which copies its value. See [Copy and Today buttons](#copy-and-today-buttons). |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Copy and Today buttons

**Show a Copy button** puts a Copy button beside a field. It copies the value as the field shows it: a list field's chosen labels joined by commas, a Display value's text. A date, time or date-and-time field copies its value in the stored form, such as `2026-12-10` or `2026-12-10T14:30`, which reads the same wherever it is pasted. An empty field copies nothing and leaves the clipboard as it was. It works on fields a visitor can edit and on read-only ones, and it never changes the value. Text boxes, text areas, numbers, dates, times, date-and-time fields, color pickers, Display values, selects, searchable selects and shuttles offer it. Browsers offer the clipboard only on HTTPS pages and on localhost, so elsewhere the button is not shown.

An editable date field has a **Today** button beside it that fills in today's date, on the site's clock when **Settings → AppBlocks → Time zone** sets one and the browser's otherwise. Field rules run as if the visitor had typed the date. A field that is read only, or that a Read Only condition or a field rule locks, has no Today button. **Hide Today button** leaves it out.

## Saving with the keyboard

Ctrl+S, or Cmd+S on a Mac, saves the form that holds the focus, or the first form on the page that is displayed when the focus is elsewhere. It works as a click on the form's Save button: the focus moves to the button, so a searchable select keeps the text typed into it, and the form makes its usual checks before it saves. A form without a Save button, such as a view-only form, leaves the browser's own shortcut alone. While a save is under way, the shortcut does nothing.
