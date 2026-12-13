# LARC045 — Repository never uses Transaction

**Severity:** Info  **Domain:** Data  **Code fix:** Yes: passes `Transaction` to every database call of the class

## What it detects

A non-abstract `RepositoryBase`-derived class that makes at least one database-operation call (Dapper or `DbConnection`, same predicate as [LARC041](LARC041.md)) but never references the `Transaction` member anywhere in the type. Such a repository can never participate in unit-of-work mode: every operation runs outside the ambient transaction.

## ❌ Bad

```csharp
public class OrderRepository : RepositoryBase
{
    public async Task<Order?> GetAsync(IDbConnection conn, Guid id)
    {
        return await conn.QuerySingleOrDefaultAsync<Order>(sql); // warns on OrderRepository: Transaction is never used
    }
}
```

## ✅ Good

```csharp
public class OrderRepository : RepositoryBase
{
    public async Task<Order?> GetAsync(IDbConnection conn, Guid id)
    {
        return await conn.QuerySingleOrDefaultAsync<Order>(sql, transaction: Transaction); // no warning
    }
}
```

## Code fix

**Pass Transaction to every database call** appends `Transaction`, under the real name of the target's transaction parameter, to each database-operation call of the flagged class that does not pass one. All calls change in one step, and Fix All covers every flagged class.

A call is left unchanged when:

- it already passes a transaction, even `null`;
- the called method has no transaction parameter;
- the change would not compile or would change meaning, under the same checks as the [LARC041](LARC041.md) fix (incompatible parameter type, `static` context, a member or local hiding `Transaction`, or a different overload being bound);
- it runs on a connection that is not the repository's: one from `GetConnection(factory)` / `GetConnectionAsync(factory, ...)`, from `IConnectionFactory.GetConnection()`, created with `new`, or held in a field or property other than `DbConnection`. For a local, its initializer and every assignment in the method are checked.

The fix is not offered when no call is left to change.

## Suppression

```csharp
#pragma warning disable LARC045
public class OrderRepository : RepositoryBase
#pragma warning restore LARC045
```

```ini
# .editorconfig
dotnet_diagnostic.LARC045.severity = none
```

## Scope & limitations

The code fix only skips connections it can prove are not the repository's. A connection received as a parameter is assumed to be the repository's, as is one returned by any other method: if it is not, the call fails at runtime in unit-of-work mode once it receives the transaction, so check where those come from. Calls left unchanged by the fix stay outside the unit of work, and the rule no longer reports them once another call references `Transaction`.

Only non-abstract classes deriving from `RepositoryBase` are examined; abstract classes and classes with no database-operation calls are skipped. A single `Transaction` reference anywhere in the type satisfies the rule — this is a presence check only, the same dual self-managed/unit-of-work model as [LARC041](LARC041.md). The reference must resolve to `RepositoryBase.Transaction` itself: a `new`-shadowed `Transaction` member declared on the repository does not satisfy the rule, so such a repository still (correctly) reports — the shadow hides the unit-of-work transaction. For why `ReleaseConnection` (not `using`) is the one correct disposal path in both modes, see [LARC044](LARC044.md).

## Related

- [LARC041](LARC041.md) — missing transaction in repository call (per-call version of this check)
- [LARC044](LARC044.md) — missing `ReleaseConnection` after `GetConnection[Async]` (dual-mode rationale)
- [LARC040](LARC040.md) — sync `GetConnection` in async method
