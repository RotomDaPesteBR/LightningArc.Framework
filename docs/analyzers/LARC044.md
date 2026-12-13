# LARC044 — Missing ReleaseConnection after GetConnection

**Severity:** Warning  **Domain:** Data  **Code fix:** Yes

## What it detects

A `GetConnection()`/`GetConnectionAsync()` call with no matching `ReleaseConnection(...)` in a `finally` block of the same method. When the connection is stored in a local, the `finally` must release **that local**: releasing a different one does not count. An unreleased factory-acquired connection leaks when the repository owns its connection.

## ❌ Bad

```csharp
public User Get(Guid id)
{
    var conn = GetConnection(); // warns: never released
    return conn.QuerySingle<User>(sql);
}
```

## ✅ Good

```csharp
public User Get(Guid id)
{
    var conn = GetConnection();
    try
    {
        return conn.QuerySingle<User>(sql);
    }
    finally
    {
        ReleaseConnection(conn); // no warning
    }
}
```

## Code fix

**Release the connection in a finally block** (`LARC044.TryFinally`) moves every statement after the acquisition into a `try` and releases the local in its `finally`:

```csharp
var conn = GetConnection();
try
{
    return conn.QuerySingle<User>(sql);
}
finally
{
    ReleaseConnection(conn);
}
```

When the only following statement is already a `try` with a `finally`, `ReleaseConnection(conn);` is appended to that `finally`. There is no Fix All, because nested wraps overlap.

The fix is offered only when the acquisition initializes the single variable of a non-`using` local declaration inside a block, and at least one statement follows. It is withheld when releasing at the end of the block could change behavior or break the build:

- the connection is acquired through another instance (`other.GetConnection()`), or the local's type is not a `DbConnection`;
- the local is used in a lambda, anonymous method, local function or query;
- the following statements write the local (assignment, `ref` or `out`);
- the connection, or something that may hold it, is returned or yielded. "May hold it" covers commands, readers, other disposables, lazy sequences, interfaces (so `return await c.QueryAsync<T>(sql);`, whose result is interface-typed, gets no fix), delegates, `object`, new objects given the connection, and classes whose constructors, fields or properties take or expose a connection, command, reader or transaction;
- such a value is stored outside the following statements. Assigning it to a local declared there is allowed, including `new SqlCommand { Connection = conn }`. So is assigning it to a member (`cmd.Connection = conn`) when that local was declared there with `new` or a call on the connection or something holding it, and is never assigned again; any other local, including a `foreach` variable, may be an alias of a longer-lived object. Such locals are then checked too, as are pattern and `foreach` variables;
- such a value is passed to a method on a field, property or parameter, to `Add`, `AddRange`, `Enqueue`, `Push`, `Insert`, `TryAdd` or a `Set*` method, or to a call that also has `ref`/`out` arguments;
- a task involving the connection is not consumed where it is created (`await`, `.Result`, `.Wait()` or `.GetAwaiter().GetResult()`), including a task stored in a local and awaited later;
- the following statements already call `ReleaseConnection` on the local (it would run twice);
- a local function or label among the following statements is referenced from before them;
- preprocessor directives follow the declaration, or the existing `finally` never completes.

The escape check is a conservative heuristic, not data-flow analysis. Other code that receives the connection and keeps it is not detected: `Register(conn)`, a method on a local object such as `registry.Register(conn)`, or a wrapper that stores it only as `object`. Review the result in those cases. It can also withhold the fix for code that is safe, for example when returning a value typed `object`, an interface or a type parameter.

## Suppression

```csharp
#pragma warning disable LARC044
var conn = GetConnection();
#pragma warning restore LARC044
```

```ini
# .editorconfig
dotnet_diagnostic.LARC044.severity = none
```

## Dual-mode rationale: why ReleaseConnection, not `using`

`RepositoryBase` supports two modes: self-managed (it creates the connection via the factory and owns it) and unit-of-work (constructed with an external connection/transaction it does not own). `ReleaseConnection` **no-ops when the connection came from an externally-provided `DbConnection` or an active `DbTransaction`**, so the repository never closes a connection it doesn't own. A bare `using` on the acquired connection would close it unconditionally, breaking unit-of-work mode. `ReleaseConnection` in a `finally` is therefore the one correct disposal path in both modes — which is why this rule flags its absence with high confidence instead of treating `using` as an acceptable alternative. ([LARC041](LARC041.md) and [LARC043](LARC043.md) share this model.)

## Scope & limitations

A directly-returned acquisition (`return GetConnection(...);`, `=> GetConnection(...)`, optionally awaited, with or without `ConfigureAwait`) is treated as forwarding to the caller's ownership and skipped — this keeps `RepositoryBase`'s own forwarding overloads quiet. Only regular method bodies are examined (constructors, field initializers, and local functions are out of scope). Acquire-in-one-method/release-in-another false-positives by design: the check is purely syntactic within one method and never does call-graph analysis. A `finally` calling an unrelated same-named `ReleaseConnection` does not satisfy the rule (the call must resolve to `RepositoryBase.ReleaseConnection`). Parenthesized or null-forgiving forwarding (`return (c);`, `return c!;`) still reports: the forwarding exclusion matches only the exact forwarding operand.

The per-local check applies when the acquisition (optionally awaited, with or without `ConfigureAwait`) initializes a local or is assigned to one. Casts, parentheses and `!` around the acquired value are ignored, and `ReleaseConnection(c!)`, `((c))`, `((DbConnection)c)` and `(c as DbConnection)` all count as releasing `c`. Other shapes (stored in a field, passed straight to another call, chosen by a conditional `?:` or `??`, assigned with `??=`, or converted with `as`) are satisfied by any `RepositoryBase.ReleaseConnection` in a `finally`. The check is not flow-sensitive: releasing an alias (`var d = c; ... ReleaseConnection(d);`) reports, and reassigning a local before releasing it is not detected.

> **Upgrading:** this stricter check can surface new warnings in existing code, typically a method that acquires two connections and releases only one. Those are real leaks.

## Related

- [LARC043](LARC043.md) — `ReleaseConnection(null)`
- [LARC041](LARC041.md) — missing transaction in repository call
- [LARC040](LARC040.md) — sync `GetConnection` in async method
