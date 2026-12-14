# LARC009 — `Map` returns a nested Result

**Severity:** Warning  **Domain:** Result  **Code fix:** Yes: rename to `Bind`/`BindAsync`

## What it detects

A `Map` or `MapAsync` pipeline step from `LightningArc.Results` whose value is itself a `Result`/`Result<T>`. The pipeline then carries a `Result<Result<T>>`: the outer Result is a success even when the inner one failed, so the inner error is never propagated.

## ❌ Bad

```csharp
Result<Result<User>> user = id.Map(value => FindUser(value)); // warns: FindUser returns Result<User>
var saved = await userTask.MapAsync(u => Save(u)); // warns
```

## ✅ Good

```csharp
Result<User> user = id.Bind(value => FindUser(value));
var saved = await userTask.BindAsync(u => Save(u));
```

## Code fix

**Use Bind** / **Use BindAsync** renames the method. **Fix All** is supported.

## Suppression

```csharp
#pragma warning disable LARC009
var nested = id.Map(value => FindUser(value));
#pragma warning restore LARC009
```

```ini
# .editorconfig
dotnet_diagnostic.LARC009.severity = none
```

## Scope & limitations

Only fires on the `Map`/`MapAsync` extension methods of `LightningArc.Results`. A consumer's own `Map` does not trigger it.

The fix is not offered when:

- there is no matching `Bind`: none produces a non-generic `Result`, so `Map(x => Result.Success())` needs a manual rewrite;
- the rewritten code would not compile, for example because later code reads the nested Result;
- the call would stay nested, because of explicit type arguments (`Map<int, Result<int>>`) or a target declared as `Result<Result<T>>`.

## Related

- [LARC003](LARC003.md) — discarded `Result`
