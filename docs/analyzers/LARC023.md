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

Rewrites `class` to `record`. The fix is withheld when the swap would change runtime behavior or not compile:

- the type hand-writes equality or construction semantics: an `Equals(object)`/`GetHashCode()` override, an `==`/`!=` operator, or a constructor with a body (block or `=>`);
- the class has a primary constructor, whose parameters would become public record properties with `Deconstruct` and `ToString` entries;
- the class has a base class other than `object`, since a record can only inherit from `object` or another record (CS8864);
- a class anywhere in the solution derives from it (CS8865);
- the class is `partial` with more than one declaration, since only one part would become a `record` (CS0261);
- it declares a member named `Clone`, `EqualityContract` or `PrintMembers`, which records reserve;
- it declares a `ToString()`, `GetHashCode()` or `Equals(object)` that is not an `override` method (for example with `new`), or a non-method member with one of those names;
- it declares an `Equals(SameType)` that a record rejects: one that is not public (CS8873), is `static` (CS8877), does not return `bool` (CS8874), or is non-virtual in a class that is not `sealed` (CS8872).

A plain type with none of these still offers the fix.

A typed `Equals(T)` that is `virtual`, or declared in a `sealed` class, does not withhold the fix. After the conversion, `==` and `Equals(object)` call that method instead of comparing references. The record's `GetHashCode()` is still generated from the fields, so check that it agrees with your `Equals(T)`.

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

Only `class` declarations are examined; anything already a `record` is out of scope. Recognition is structural (any `IValueObject` implementer, not just built-in types). The fix declines the cases listed under Code fix; otherwise review the type before applying it.

## Related

- [LARC020](LARC020.md) — implicit string to ValueObject conversion
- [LARC021](LARC021.md) — null ValueObject conversion to string
