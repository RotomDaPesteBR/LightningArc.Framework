# LARC041 — Missing transaction in repository call

**Severity:** Info  **Domain:** Data  **Code fix:** Yes: appends `<parameter>: Transaction`

## What it detects

A Dapper (`Query`/`QueryAsync`/`Execute`/`ExecuteAsync`/`QuerySingle*`/`QueryFirst*`) or `DbConnection` operation call inside a `RepositoryBase`-derived class that does not pass the `Transaction` property. Without it the operation runs outside the ambient unit-of-work transaction.

The warning marks only the method name (`QueryAsync` in `conn.QueryAsync<User>(sql)`).

## ❌ Bad

```csharp
var users = await conn.QueryAsync<User>(sql); // warns: no transaction argument
```

## ✅ Good

```csharp
var users = await conn.QueryAsync<User>(sql, transaction: Transaction); // no warning
```

## Code fix

Appends `Transaction` as a named argument, using the real name of the target's transaction parameter (`transaction: Transaction`, or e.g. `tx: Transaction` when the parameter is declared as `IDbTransaction? tx`).

The fix is not offered when the result would not compile or would change meaning:

- the parameter type does not accept `DbTransaction?` (for example a provider-specific transaction type);
- the call is in a context without access to the instance field, such as a `static` method or lambda;
- a local, parameter or member named `Transaction` hides the `RepositoryBase` field;
- adding the argument would bind the call to a different overload;
- the call runs on a connection that is not the repository's, which would fail at runtime with the repository transaction: one from `GetConnection(factory)` / `GetConnectionAsync(factory, ...)`, from `IConnectionFactory.GetConnection()`, created with `new`, or held in a field or property other than `DbConnection`. For a local, its initializer and every assignment in the method are checked.

A connection received as a parameter is assumed to be the repository's, as is one returned by any other method. Check where those come from before applying the fix.

**Fix All** works on the containing member, containing type, document, project or solution, with the same conditions: calls that do not meet them are left unchanged, and the others are fixed.

## Suppression

The warning is on the method name, so in a call split over several lines `#pragma warning disable` must cover the line with that name.

```csharp
#pragma warning disable LARC041
var users = await conn.QueryAsync<User>(sql);
#pragma warning restore LARC041
```

```ini
# .editorconfig
dotnet_diagnostic.LARC041.severity = none
```

## Scope & limitations

This is a **presence check only**: passing `transaction: Transaction` satisfies the rule even when `Transaction` is null at runtime (self-managed mode) — by design for the dual self-managed/unit-of-work model. A named argument for the transaction parameter (by its real name, or `transaction:`) or a positional argument at that parameter's index both count as provided. A differently named argument at that index does not. Only calls inside a `RepositoryBase`-derived class are examined, and only methods that actually declare a transaction parameter (a `transaction` name or `DbTransaction`-typed parameter) can trigger the rule. For why `ReleaseConnection` (not `using`) is the one correct disposal path in both modes, see [LARC044](LARC044.md).

## Related

- [LARC044](LARC044.md) — missing `ReleaseConnection` after `GetConnection[Async]` (dual-mode rationale)
- [LARC040](LARC040.md) — sync `GetConnection` in async method
- [LARC043](LARC043.md) — `ReleaseConnection(null)`
