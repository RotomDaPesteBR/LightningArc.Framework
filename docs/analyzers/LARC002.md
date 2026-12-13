# LARC002 — Unsafe access to Result.Error

**Severity:** Warning  **Domain:** Result  **Code fix:** Yes: wraps the access in `TryGetError(out var error)`

## What it detects

Reads of `.Error` on a `Result`/`Result<T>` that is not proven to be a failure at that point. Accessing `.Error` on a success throws, so the analyzer requires a failure guard or a `TryGetError` call first.

## ❌ Bad

```csharp
Result<User> result = GetUser(id);
Error err = result.Error; // warns: may throw if result is a success
```

## ✅ Good

```csharp
Result<User> result = GetUser(id);
if (result.IsFailure)
{
    Error err = result.Error; // guarded: no warning
}

if (result.TryGetError(out var err))
{
    Log(err); // no warning
}
```

## Code fix

Wraps the statement in `if (result.TryGetError(out var error)) { ... }`. The variable is named `error`, or `error2`, `error3`… if that name is taken. Offered for expression statements and local declarations only: not for `return`, expression-bodied members, `using` declarations, a statement before an `else`, `.Error` read inside a lambda, anonymous method, local function or query, a receiver declared by the statement itself, a receiver that is not a local, parameter, field or property chain or that the statement assigns, `.Error` as a `nameof` operand, when `.Error` is only conditionally evaluated (a `?:` branch, the right of `&&`, `||`, `??` or `??=`, after `?.`, a `switch` expression arm), or when a variable declared or assigned by the statement is needed afterwards (including by later top-level statements). Comments and directives above the statement move above the new `if`. Only direct reads of the flagged receiver are replaced by the variable; reads inside lambdas, local functions, queries and `nameof` stay as written.

Limitations: the wrap skips the whole statement on success, where the original threw. Fix All applies the fixes one at a time, so wraps in the same block get distinct variable names. Its scopes are the containing member, containing type, document, project and solution.

## Suppression

```csharp
#pragma warning disable LARC002
Error err = result.Error;
#pragma warning restore LARC002
```

```ini
# .editorconfig
dotnet_diagnostic.LARC002.severity = none
```

## Scope & limitations

No diagnostic when the access is guarded: an `IsFailure` check in an `if`/ternary/`&&`/`||`, a `TryGetError` call, or a preceding early exit on `IsSuccess` (`return`/`throw`/`continue`/`break`). Accesses inside conversion operators and accesses with the null-forgiving operator (`result.Error!`) are also exempt.

## Related

- [LARC001](LARC001.md) — unsafe `.Value` access
- [LARC005](LARC005.md) — shadowed `Result` error
