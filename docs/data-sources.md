# Procedures in SQL data sources

The Code plugin registers database and C# procedures for use by SQL data sources. Select a connection and enter the registered name in the row source.

```text
PROCEDURE OrderList(customerId => :PARAM.customer, status => :PARAM.status)
```

Arguments may be quoted strings, numbers, NULL or bind variables. Double a single quote inside a quoted string. Row sources accept `:PARAM.name`, `:APP.name`, `:USER_SID`, `:USER_NAME`, `:USER_KEY`, `:USER_EMAIL`, `:NOW`, `:NOW_UTC` and `:REPORT.name`. A write may also use `:FIELD.alias`. User values require a signed-in account. The procedure receives its server-supplied member groups when it declares the corresponding context parameter.

## Reading

A table-returning database function runs in SQL. Its results can be filtered, ordered and paged by the data source and used by Interactive Reports. A database procedure or C# method returns a bounded set of rows in memory. Map its result columns when the schema cannot be discovered. Publishing never executes the procedure to discover its schema.

An in-memory source can supply forms, lists of values and API endpoints. SQL row restrictions and Interactive Reports require a function, view or SELECT. Apply any necessary row restriction inside the in-memory procedure and enforce access through the data source and procedure policies. A keyed or scoped read checks the returned keys and link values.

## Writing

On the **Advanced** tab, each custom statement section can name a procedure:

```text
-- insert
PROCEDURE AddOrder
-- update
PROCEDURE UpdateOrder
-- delete
PROCEDURE DeleteOrder
```

Inputs bind to matching field aliases or columns, ignoring case and underscores. Explicit arguments override ordinary field binding. Verified keys, parent links and audit values cannot be overridden. Updates include the current values of fields omitted from the submission. A procedure must return each new key as a named output, a result column or a supplied natural key. A single key may also be returned as a scalar. The source reloads the new record before committing.

For a Create-only form, leave the row source empty and enable only **Allow insert**. Fields come from the insert procedure's inputs. The form returns the submitted values and keeps a submission receipt so a retry does not write again. Create-only sources cannot supply lists, reports or detail batches.

The default concurrency mode is LastSaveWins. Checksum requires a physical target with mapped keys that can be locked. The editor refuses Checksum for a procedure without such a target.

## Transactions and access

The source and its procedures share the open connection and transaction for a save. Master and detail sources must share a connection. A participating procedure must not commit, roll back, issue implicitly committing DDL or move writes to another transaction. A refused write or failed read-back rolls back the batch.

The source's access rules, backing class and policies still apply. The procedure's caller rule and policies also apply on every invocation, including reads needed during a save. A procedure with no additional caller rule defers to the source's access rules. Changes to a procedure's availability, signature, caller rules or serving code invalidate the source contract and require an open form to reload.
