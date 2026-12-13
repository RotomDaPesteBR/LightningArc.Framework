# LARC023 — ValueObject should be a record

**Severity:** Warning  **Domain:** ValueObject  **Code fix:** Yes: converts the `class` to a `record`

## What it detects

A ValueObject (a type implementing `IValueObject`/`IValueObject<T>` or inheriting a known ValueObject type) declared as a `class`. ValueObjects need value-based equality, which records provide by default.

## ❌ Bad

```csharp
public class Money : IValueObject<decimal> // warns: should be a record
{
    public decimal Value { get; }
}
```

## ✅ Good

```csharp
public record Money : IValueObject<decimal>
{
    public decimal Value { get; }
}
```

## Code fix

Rewrites `class` to `record`. The fix is withheld when the type hand-writes equality or construction semantics — an `Equals`/`GetHashCode` override, an `==`/`!=` operator, or a constructor with a body (block or `=>`) — where the swap would change runtime behavior. It is also withheld when the class has a base class other than `object`, since a record can only inherit from `object` or another record (CS8864). It is also withheld when the class is `partial` with more than one declaration (only one part would become a `record`, CS0261) or when another class derives from it (CS8865). A plain type with none of these still offers the fix.

## Suppression

```csharp
#pragma warning disable LARC023
public class Money : IValueObject<decimal> { ... }
#pragma warning restore LARC023
```

```ini
# .editorconfig
dotnet_diagnostic.LARC023.severity = none
```

## Scope & limitations

Only `class` declarations are examined; anything already a `record` is out of scope. Recognition is structural (any `IValueObject` implementer, not just built-in types). The fix declines hand-written equality/construction cases and classes with a base class, derived classes or several partial declarations (see Code fix). Derived classes are only searched for in the same project, so check referencing projects before applying it; otherwise review the type before applying it.

## Related

- [LARC020](LARC020.md) — implicit string to ValueObject conversion
- [LARC021](LARC021.md) — null ValueObject conversion to string
