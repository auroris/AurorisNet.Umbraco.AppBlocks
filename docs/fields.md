# Form fields

Place a field inside a form and bind it to a field exposed by its form class or published data source. The settings below use the labels editors see in Umbraco. Aliases identify the same settings in code.

## Text box (`appText`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the field's value without showing the field, for keys and foreign keys. The browser still sends what the person could change, so a value that must be trusted belongs to the resource. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. A select shows it as its empty choice. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Text area (`appTextArea`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the field's value without showing the field, for keys and foreign keys. The browser still sends what the person could change, so a value that must be trusted belongs to the resource. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. A select shows it as its empty choice. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Number (`appNumber`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the field's value without showing the field, for keys and foreign keys. The browser still sends what the person could change, so a value that must be trusted belongs to the resource. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. A select shows it as its empty choice. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Date (`appDate`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the field's value without showing the field, for keys and foreign keys. The browser still sends what the person could change, so a value that must be trusted belongs to the resource. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. A select shows it as its empty choice. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Checkbox (`appCheckbox`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the field's value without showing the field, for keys and foreign keys. The browser still sends what the person could change, so a value that must be trusted belongs to the resource. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. A select shows it as its empty choice. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

## Select (`appSelect`)

| Setting | Alias | Behaviour |
| --- | --- | --- |
| Default value | `defaultValue` | Fills the field when a new record leaves it empty. Text, or one of :USER_SID, :USER_NAME, :USER_KEY, :USER_EMAIL, :NOW, :NOW_UTC, :PARAM.name for a parameter of the page's address, or :APP.name for a value the application's bind variable provider computes, such as :APP.tenant. |
| Field binding | `field` | The field key on the form class or data source. |
| Help | `helpText` | Help displayed alongside the field. |
| Hidden | `hidden` | Submits the field's value without showing the field, for keys and foreign keys. The browser still sends what the person could change, so a value that must be trusted belongs to the resource. |
| Label | `label` | The label shown to the visitor. |
| Placeholder | `placeholder` | Shown in the empty field. A select shows it as its empty choice. |
| Read only on this form | `readOnly` | Display the value without allowing edits. |
| Required on this form | `required` | Require a value when the visitor saves. |
| Width | `width` | Columns of the twelve-column grid the field spans, from 1 to 12. Empty keeps the size the block has in the grid. |
| List of values | `listOfValues` | Optional published list. When empty, use the field choices supplied by its resource. |
| Visibility | `blockVisibility` | Always visible by default. Add a condition to hide the block with display: none when the condition fails. |
| Security | `blockSecurity` | Always rendered by default. Add a condition to omit the block and its children when the condition fails. |
| Read Only | `blockReadOnly` | Never read only by default. When any condition matches, visitors can see the values but cannot change them through this block. |

