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
- it declares an `Equals(SameType)` of any kind (`sealed`, `virtual` or an explicit `IEquatable<T>` implementation): the record would generate `GetHashCode()` from the fields while equality stayed hand-written, so equal values could hash differently.

A plain type with none of these still offers the fix. Converting it replaces reference equality with value equality, which is the point of this rule.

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
