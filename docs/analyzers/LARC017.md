# LARC017 — `Error` is created and discarded

**Severity:** Warning  **Domain:** Result  **Code fix:** Yes: return the error

## What it detects

An expression statement that produces a `LightningArc.Results.Error` (or a derived type) and drops it: a factory call such as `Error.Validation.MissingField("name");`, or `new SomeError();`. Creating an error does nothing by itself, so this is usually a missing `return`, and execution carries on as if nothing had failed.

## ❌ Bad

```csharp
Result Validate(string? name)
{
    if (name is null)
    {
        Error.Validation.MissingField("name"); // warns
    }

    return Result.Success();
}
```

## ✅ Good

```csharp
Result Validate(string? name)
{
    if (name is null)
    {
        return Error.Validation.MissingField("name");
    }

    return Result.Success();
}
```

An error that is used in any way is not reported: returned, passed as an argument, assigned, accumulated with `+=`, or explicitly discarded with `_ = `.

## Code fix

**Return the error** prefixes the statement with `return`. This changes control flow: the statements after it no longer run on that path. There is no **Fix All**, so each site is reviewed on its own.

## Suppression

```csharp
#pragma warning disable LARC017
Error.Validation.MissingField("name");
#pragma warning restore LARC017
```

```ini
# .editorconfig
dotnet_diagnostic.LARC017.severity = none
```

## Scope & limitations

Only fires on invocation, object creation and member access statements whose type is `LightningArc.Results.Error` or derives from it. A consumer's own type named `Error` does not trigger it.

The rule looks at the type, not at where the error came from: any invocation statement typed as an `Error` is reported, even if it did not create the error (for example `queue.Dequeue();` on a `Queue<Error>`); write `_ = queue.Dequeue();` to discard it deliberately. An `await` statement, such as `await GetErrorAsync();`, is not reported.

The fix is not offered when:

- the enclosing method, local function or lambda cannot return the error (it must return `Result`, `Result<T>` or `Error` itself, or be `async` returning `Task`/`ValueTask` of one of those, with no `yield` and no `ref` return; `Result<Error>` does not qualify);
- the statement is not directly inside a block (for example `if (x) Error.Validation.MissingField("x");`, a `switch` section or a top-level statement);
- the method returns `Result<T>` (or a Task of it) where `T` is an `Error` type the discarded error converts to, for example `new MyError();` in a `Result<MyError>` method: `return` would produce a successful result holding the error;
- the statement is inside a `finally` block;
- an `out` parameter is not yet assigned at that point.

## Related

- [LARC003](LARC003.md) — discarded `Result`
