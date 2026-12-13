# LARC001 — Unsafe access to Result.Value

**Severity:** Warning  **Domain:** Result  **Code fix:** Yes: returns the error early, or wraps the access in `TryGetValue(out var value)`

## What it detects

Reads of `.Value` on a `Result`/`Result<T>` that is not proven to be a success at that point. Accessing `.Value` on a failure throws, so the analyzer requires a success guard or a `TryGetValue` call first.

## ❌ Bad

```csharp
Result<User> result = GetUser(id);
string name = result.Value.Name; // warns: may throw if result is a failure
```

## ✅ Good

```csharp
Result<User> result = GetUser(id);
if (result.IsSuccess)
{
    string name = result.Value.Name; // guarded: no warning
}

if (result.TryGetValue(out var user))
{
    string name = user.Name; // no warning
}
```

## Code fix

Two actions, offered only when the result compiles. Neither is offered for expression-bodied members.

**Return the error early** (listed first) inserts `if (result.IsFailure) return result.Error;` before the first statement of the block that itself always reads `.Value` unguarded on that receiver, so declarations keep their scope and Fix All adds a single guard. Reads in nested blocks, lambdas, queries or conditional branches never decide where the guard goes. Inside an outer `if (other.IsFailure)` block, the inserted `return x.Error;` may be reported by [LARC005](LARC005.md), which has its own fix. Offered when:

- the receiver is a local or parameter (not a call, property or field);
- the enclosing method, local function or lambda returns exactly `Result`, `Result<T>` or `Error` (or is `async` and returns `Task<T>`/`ValueTask<T>` of one of those; types derived from them, such as `AggregateError`, do not qualify) and is not an iterator; `Result<Error>` and `ref` returns do not qualify;
- the insertion point is not inside a `finally` block, and every `out` parameter is already assigned there;
- the statement reading `.Value` sits directly in a `{ }` block and always evaluates it (not in a lambda, query or conditionally evaluated expression);
- the receiver is neither declared nor written between the insertion point and that statement.

**Use TryGetValue instead** wraps the statement in `if (result.TryGetValue(out var value)) { ... }`. The variable is named `value`, or `value2`, `value3`… if that name is taken. Offered for expression statements and local declarations only, and withheld when:

- a variable declared by the statement is used later;
- a variable assigned by the statement would be left unassigned;
- the statement is a `using` declaration, or sits before an `else`;
- `.Value` is read inside a lambda, anonymous method, local function or query within the statement;
- the receiver is declared by the statement itself (for example an `out var`);
- the receiver is not a local, parameter, field or property chain (for example `Get().Value` or `items[0].Value`), or the statement assigns it: the condition evaluates it before the rest of the statement;
- `.Value` appears only as a `nameof` operand (neither action is offered);
- `.Value` is only conditionally evaluated: in a `?:` branch, on the right of `&&`, `||`, `??` or `??=`, after `?.`, or in a `switch` expression arm.
In top-level programs, a variable used by any later top-level statement counts as used later.

Comments and directives above the statement move above the new `if`. Only direct reads of the flagged receiver are replaced by the variable; reads inside lambdas, local functions, queries and `nameof` stay as written.

Limitations: the wrap skips the whole statement on failure, where the original threw.

**Fix All** covers only **Return the error early**. Skipping a statement on failure is a decision to take at each site, so choosing Fix All on **Use TryGetValue instead** changes nothing. Its scopes are the containing member, containing type, document, project and solution.

## Suppression

```csharp
#pragma warning disable LARC001
string name = result.Value.Name;
#pragma warning restore LARC001
```

```ini
# .editorconfig
dotnet_diagnostic.LARC001.severity = none
```

## Scope & limitations

No diagnostic when the access is guarded: an `IsSuccess` check in an `if`/ternary/`&&`/`||`, a `TryGetValue` call, or a preceding early exit on `IsFailure` (`return`/`throw`/`continue`/`break`). Accesses inside conversion operators and accesses with the null-forgiving operator (`result.Value!`) are also exempt. Note the widened receiver check: the rule matches non-generic `Result` too, but non-generic `Result` has no `.Value` member, so such code already fails to compile for an unrelated reason.

## Related

- [LARC002](LARC002.md) — unsafe `.Error` access
- [LARC003](LARC003.md) — discarded `Result`
- [LARC005](LARC005.md) — shadowed `Result` error
