# LARC060 — Missing .ToEndpointResult() in Minimal API

**Severity:** Warning  **Domain:** Web  **Code fix:** Yes

## What it detects

A Minimal API `MapGet`/`MapPost`/`MapPut`/`MapDelete`/`MapPatch`/`MapMethods` handler returning `Result`/`Result<T>`, directly or through `Task`/`ValueTask`, without calling `.ToEndpointResult()`. Handlers can be lambdas (expression or block bodied) or method groups (`app.MapGet("/users", GetUsers)`). Without it the `Result` is default-JSON-serialized instead of being mapped to the correct HTTP status code.

For a lambda, the warning marks only its `=>`; for a method group, the argument.

## ❌ Bad

```csharp
app.MapGet("/users/{id}", (Guid id) => GetUser(id)); // warns: Result serialized as JSON
```

## ✅ Good

```csharp
app.MapGet("/users/{id}", (Guid id) => GetUser(id).ToEndpointResult()); // no warning
```

## Code fix

Available (single action). The fix appends `.ToEndpointResult()` to the lambda's returned expression — one edit for expression-bodied lambdas, one edit per `return` for block-bodied ones (returns inside a nested lambda are left alone, since they map a different `Result`). The returned expression is parenthesized when needed (`(await GetAsync()).ToEndpointResult()`), and `using LightningArc.Results.AspNetCore;` is added when `ToEndpointResult` is not already in scope.

A returned `Task<Result>`/`ValueTask<Result>` is awaited first, and the lambda gains `async`:

```csharp
app.MapGet("/users", () => GetUsersAsync());
// becomes
app.MapGet("/users", async () => (await GetUsersAsync()).ToEndpointResult());
```

Making the lambda `async` turns a synchronous throw into a faulted task. This is treated as behavior-preserving: in the Minimal API pipeline both reach the same exception handler.

Method-group handlers have no body to rewrite, so no fix is offered. Wrap them in a lambda by hand.

The fix is not offered when it would not compile:

- the project does not reference `LightningArc.Results.AspNetCore`;
- the lambda's return type is fixed to a `Result` (explicit return type, or a cast to a delegate such as `Func<Result>`);
- a returned expression is not a `Result` (or task of it) of its own (`default`, `new()`, `null`, an `Error`);
- the `return`s of a block lambda yield different `Result` types (e.g. `Result<int>` and `Result`);
- the namespace is imported in another namespace block of the file, but not where the lambda is;
- the lambda would become `async` but cannot (a `ref`/`out` parameter, a `return` inside `lock`);
- the rewritten lambda would bind the `Map*` call to another overload (an expression-bodied `async` lambda taking only `HttpContext` would become a `RequestDelegate` and discard the value).

The fix is also not offered when `async` would change behavior: a non-async block lambda returning a task and containing a `try` or a `using`, where awaiting would start catching the task's exceptions or delay disposal.

## Suppression

The warning is on the lambda's `=>` (or the method group), so in a handler split over several lines `#pragma warning disable` must cover the line with that `=>`.

```csharp
#pragma warning disable LARC060
app.MapGet("/users/{id}", (Guid id) => GetUser(id));
#pragma warning restore LARC060
```

```ini
# .editorconfig
dotnet_diagnostic.LARC060.severity = none
```

## Scope & limitations

Only lambdas and method groups passed as arguments to the six `Map*` methods (resolved on `IEndpointRouteBuilder`/`EndpointRouteBuilderExtensions`) are examined. Handlers held in a local, field or property are not followed. Handlers bound to a delegate that discards the value (`RequestDelegate`, e.g. `(HttpContext c) => GetAsync()`) are not reported. Lambdas already returning `IResult`/`EndpointResult` (or any `IResult` implementer, including via base types) are exempt, as is any lambda whose text already contains a `.ToEndpointResult(` call.

## Related

- [LARC006](LARC006.md) — redundant try-catch for Result mapping (`ResultExceptionHandler` middleware)
- [LARC001](LARC001.md) — unsafe `.Value` access
