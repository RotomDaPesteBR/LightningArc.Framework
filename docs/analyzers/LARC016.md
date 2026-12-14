# LARC016 — Async delegate passed to a synchronous Result step

**Severity:** Warning  **Domain:** Result  **Code fix:** Yes: switch to `MapAsync`/`TapAsync`/`OnFailureAsync`

## What it detects

Asynchronous work handed to a synchronous pipeline step from `LightningArc.Results`. Nothing awaits it:

- `Map` with a lambda that returns a `Task`/`ValueTask` produces a `Result<Task<T>>`;
- `Tap`/`OnFailure` with an `async` lambda runs it as `async void`, so its exceptions cannot be caught;
- `Tap`/`OnFailure` with a lambda that returns a Task drops that Task.

## ❌ Bad

```csharp
async Task SyncAsync(Result<int> user)
{
    var profile = user.Map(id => GetProfileAsync(id)); // warns: Result<Task<Profile>>
    user.Tap(async id => await AuditAsync(id)); // warns: async void
    user.OnFailure(error => LogAsync(error)); // warns: the Task is dropped
}
```

## ✅ Good

```csharp
async Task SyncAsync(Result<int> user)
{
    var profile = await user.MapAsync(id => GetProfileAsync(id));
    await user.TapAsync(async id => await AuditAsync(id));
    await user.OnFailureAsync(error => LogAsync(error));
}
```

## Code fix

**Use MapAsync** / **Use TapAsync** / **Use OnFailureAsync**:

- inside an `async` function, renames the method and awaits the call;
- in a non-async function that returns the call as its `Task<…>`, only renames the method.

There is no **Fix All**: each site changes control flow and types, so review them one at a time.

## Suppression

```csharp
#pragma warning disable LARC016
user.Tap(async id => await AuditAsync(id));
#pragma warning restore LARC016
```

```ini
# .editorconfig
dotnet_diagnostic.LARC016.severity = none
```

## Scope & limitations

Only fires on the `Map`/`Tap`/`OnFailure` extension methods of `LightningArc.Results`. Assigning the Task, as in `Tap(x => _ = SendAsync(x))`, counts as a deliberate fire-and-forget and is not reported.

When the lambda given to `Map` returns a non-generic `Task` or `ValueTask`, the message still names `MapAsync`, but `MapAsync` has no overload for it, so the fix is not offered. Use `TapAsync` instead; a `ValueTask` also needs `.AsTask()`.

The fix is not offered when:

- the enclosing function is not `async` and does not return the call as a Task;
- `await` is not allowed there, for example inside a `lock` or in the middle of a `?.` chain;
- the rewritten code would not compile, for example because later code reads the Task in `Result<Task<T>>`, or the delegate returns a `ValueTask` that `TapAsync` does not accept.

## Related

- [LARC009](LARC009.md) — `Map` returns a nested Result
- [LARC003](LARC003.md) — discarded `Result`
