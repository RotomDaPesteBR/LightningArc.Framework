# LARC003 — Result value is discarded

**Severity:** Info  **Domain:** Result  **Code fix:** Yes: propagate the failure, or discard with `_ = `

## What it detects

An expression-statement invocation or `await` whose value is a `Result`/`Result<T>` and is silently dropped. A discarded `Result` means a potential failure is never observed.

## ❌ Bad

```csharp
SaveUser(user); // warns: returns Result<User>, discarded
await SaveUserAsync(user); // warns: awaits to Result<User>, discarded
```

## ✅ Good

```csharp
Result<User> result = SaveUser(user);
if (result.IsFailure)
{
    return result.Error;
}
```

Explicit discard (when ignoring the result is deliberate):

```csharp
_ = SaveUser(user); // no warning
```

## Code fix

Two actions:

**Propagate failure** (listed first) stores the result and returns its error:

```csharp
var result = SaveUser(user);
if (result.IsFailure)
    return result.Error;
```

The local is named `result`, or `result2`, `result3`… when the name is taken. Inside an outer `if (other.IsFailure)` block, the inserted `return result.Error;` may be reported by [LARC005](LARC005.md), which has its own fix.

**Discard the return value** inserts an explicit discard: `await SaveUserAsync(user);` becomes `_ = await SaveUserAsync(user);`.

**Fix All** works for both actions, on the containing member, containing type, document, project or solution.

## Suppression

```csharp
#pragma warning disable LARC003
SaveUser(user);
#pragma warning restore LARC003
```

```ini
# .editorconfig
dotnet_diagnostic.LARC003.severity = none
```

## Scope & limitations

Only fires on invocation and `await` expression statements whose type resolves to `LightningArc.Results.Result`/`Result<T>`. Types that merely share the name (e.g. a consumer's `SearchResult`/`ApiResult`) do not trigger it. There are no recognized-safe exemptions: if the result is intentionally ignored, write the discard explicitly.

**Propagate failure** is not offered when:

- the enclosing method, local function or lambda cannot `return result.Error;` (it must return `Result`, `Result<T>` or `Error`, or be `async` returning `Task`/`ValueTask` of one of those, with no `yield` and no `ref` return; `Result<Error>` does not qualify, because an `Error` converts to it both as the value and as the failure);
- the statement is not directly inside a block (for example `if (x) Save();`, a `switch` section or a top-level statement);
- the statement is inside a `finally` block;
- an `out` parameter is not yet assigned at that point;
- the discarded value is a nullable `Result?`, which the guard would dereference.

Inside a `catch` block, **Propagate failure** returns before any later `throw;`: when the discarded call fails, the caught exception is not rethrown.

**Discard the return value** is not offered when a symbol named `_` is in scope (for example a lambda parameter `_`), because `_ = ...` would assign to it.

## Related

- [LARC001](LARC001.md) — unsafe `.Value` access
- [LARC022](LARC022.md) — discarded ValueObject creation result
