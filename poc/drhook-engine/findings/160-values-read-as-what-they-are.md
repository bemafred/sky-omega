# Finding 160 — values read as what they are

2026-12-26, omega. The plan's step 2, first part. [Finding 159](159-a-static-field-shown-as-the-values-own.md) has the table of what was shown before.

## What is shown now

| Value | Before | Now |
|---|---|---|
| `decimal` | `_flags`, `_hi32`, `_lo64` | `1234.50` |
| `DateTime` | 5251024455657387904 | `2026-12-26T01:02:03Z`; ` (local)` after a local time; neither when the kind is not specified |
| `DateTimeOffset`, `DateOnly`, `TimeOnly`, `TimeSpan` | parts or a number | `2026-12-26T01:02:03-02:30`, `2026-12-26`, `13:14:15`, `01:30:30` |
| `Guid`, `Half`, `Int128`, `UInt128` | parts or a number | as .NET writes them |
| an enum | 5 | `Friday (5)`, `Read, Delete (5)` for `[Flags]`; the number alone when no member has it |
| `int?` | 180388626433 | `42`, or `null` |
| `Point(3, 4)`, any other struct of at most 8 bytes | 17179869187 | its type and its fields |
| a property | `<Total>k__BackingField` | `Total`, and so in a path for `drhook_expand` |
| a boxed value | its type | the value, or the struct's fields |
| a `ref`, `in` or `out` parameter | not looked at before the change | what it refers to |
| a null | nothing said | `"value": null` |
| `double.NaN`, infinities | not looked at before the change; JSON has no number for them | `"NaN"` |

Each has its type's name beside it. `drhook_expand` still shows such a value's parts, so nothing can be seen less than before.

A local time has no offset in the reply: the zone is the target's, and DrHook does not know it.

## How

The bytes are read into the CLR type of the same name in DrHook, after the size is checked ([ADR-014](../../../docs/adrs/drhook/ADR-014-inspection-fault-containment.md)). A
`DateTimeOffset` is read by its fields, since the runtime chooses its layout. An enum's members are the constants in its type's metadata. No code runs in the target. Bits
that are no value of the type, as in overwritten memory, are no value here either, and the parts are shown.

The value goes to conditions and log messages as well, as that CLR type: `total > 99.95` works for a `decimal`, and `{placed}` writes the date as `drhook_locals` does. An
enum is its number there: `day == 5`.

## A condition rounded a member's number

Found while making this. A member's type is known only at the hit, so its value was converted to the other side's type:

| Condition | The member | Answered | True |
|---|---|---|---|
| `order.Ratio == 100` | 99.95 | yes | no |
| `order.Ratio > 1` | 1.4 | no | yes |

A breakpoint with such a condition stopped where it should not have, or did not stop, and said nothing of it. The operator is now chosen at the hit from the types both sides
have, as C# would. The new tests failed on the old code. Two objects compared with each other gave a silent "not equal"; that is a fault now, which says so.

## `double` to `decimal` differs between .NET 10 and .NET 11

`(decimal)99.95` with a `double` is `99.95` on .NET 10.0.16 and `99.95000000000000284217094304` on .NET 11.0.1. DrHook runs on either, so a condition converts a number as it is
written: `total == 99.95` holds for 99.95 on both.

## Not yet

Lists and dictionaries are [finding 162](162-a-collection-shows-its-elements.md). `day == DayOfWeek.Friday`, text methods, and properties of generic types in conditions are not built. `BigInteger`, `Index`,
`Range` and the like show their fields.
