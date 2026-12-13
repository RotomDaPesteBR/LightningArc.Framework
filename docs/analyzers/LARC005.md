# LARC005 — Result error is shadowed

**Severity:** Warning  **Domain:** Result  **Code fix:** Yes

## What it detects

A `return` (or arrow-expression body) that produces a *new* `Error`/`Result.Failure(...)` from inside an `if (x.IsFailure)` / `if (!x.IsSuccess)` guard without ever consuming `x.Error`. The original error — and its traceability — is silently replaced.

## ❌ Bad

```csharp
if (result.IsFailure)
{
    return Error.Validation.InvalidFormat("id"); // warns: result.Error never consumed
}
```

## ✅ Good

```csharp
if (result.IsFailure)
{
    Log(result.Error);
    return result.Error + Error.Validation.InvalidFormat("id"); // consumed: no warning
}
```

## Code fix

Available. The fix rewrites `return <newError>;` to `return <guard>.Error + <newError>;`, using the `Error` `+` accumulation idiom (a guard that already *is* an `Error` is combined bare, without `.Error`). The receiver is written as in the guard condition (`if (other.Last.IsFailure)` yields `other.Last.Error`). For `return Result.Failure(<newError>);` and `return Result<T>.Failure(<newError>);` the argument is rewritten: `return Result.Failure(<guard>.Error + <newError>);`. The new error is parenthesized when operator precedence requires it. The guard is resolved with the same logic the analyzer uses — never re-derived.

No fix is offered when:

- no failure guard resolves at the return;
- the returned expression is a `Result` other than a `Result.Failure(Error)` or `Result<T>.Failure(Error)` call, since `Error + Result` has no operator overload;
- a guard receiver cannot safely be read again, e.g. `Load().IsFailure` or `items[0].IsFailure`;
- any part of a guard receiver is written inside the guard before the return (assignment, `++`/`--`, `ref`/`out` argument, deconstruction), or anywhere in a loop of the guard that contains the return;
- the combined expression would not compile, e.g. a target-typed operand such as `flag ? default : null`;
- the return type does not accept the `Error` produced by `+`, e.g. a method returning `AggregateError`.

## Suppression

```csharp
#pragma warning disable LARC005
if (result.IsFailure)
{
    return Error.Validation.InvalidFormat("id");
}
#pragma warning restore LARC005
```

```ini
# .editorconfig
dotnet_diagnostic.LARC005.severity = none
```

## Scope & limitations

The guard must be the `x.IsFailure` / `!x.IsSuccess` shape on an `if` whose then-branch encloses the return; its `else` branch is not a failure path. Other guard shapes (`else` of `x.IsSuccess`, early returns, switch, ternaries) are not recognized. "Consumed" means any `x.Error` access (or any use of `x` itself when `x` is already an `Error`) anywhere else in the enclosing block. Only `Error`/`Result`-typed factory invocations and `new Error(...)` count as "new error" returns.

The code fix assumes a property in the guard receiver returns the same value on repeated reads. It does not detect writes made indirectly, e.g. a method called inside the guard that reassigns a field of the receiver.

## Related

- [LARC002](LARC002.md) — unsafe `.Error` access
- [LARC008](LARC008.md) — `Error` accumulated via `+=` in a loop
