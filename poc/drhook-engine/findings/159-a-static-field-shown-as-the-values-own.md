# Finding 159 — a struct's static fields were shown as its own, with false values

2026-12-26, omega, seen through the MCP at a stop in a .NET 10 program with everyday types as its variables.

## What was seen

`drhook_locals` showed of `TimeSpan span = TimeSpan.FromMinutes(90.5)`:

| Field | Shown | True |
|---|---|---|
| `Zero` | 54300000000 | 0 |
| `MinValue`, `MaxValue` | 54300000000 | the smallest and the largest |
| `_ticks` | 54300000000 | 54300000000 |

`DateTime.MinValue`, `MaxValue` and `UnixEpoch` were each equal to the variable in the same way.

## Why

The metadata lists static fields among a type's fields. DrHook asked the value for each (`ICorDebugObjectValue.GetFieldValue`) and took the runtime's refusal as
the sign of a static one. For a struct of 8 bytes the runtime does not refuse: it answers with the struct's own bits. For larger structs (`decimal`, `Guid`) the static
fields were listed too, as nodes to expand; what those held was not read.

A field asked for by name, as `drhook_expand` and conditions do, went the same way.

## What changed

The field's own attribute in the metadata decides (`fdStatic`, which a `const` has too), in the one place that both ways go through. A static field is not listed, and not
found by name. `ValuesShownTest` fails without the change. Reading a static field truly, from its type, is not built.

## What else the program showed, for the plan's step 2

| Value | Shown today |
|---|---|
| `decimal`, `Guid`, `DateTimeOffset`, `Int128` | its parts, no value |
| `DateTime`, `TimeSpan`, `DateOnly`, `TimeOnly`, `Half` | the raw number, no type name |
| an enum | the number, no name of the member or the type |
| `int?` | its 8 bytes as one number (42 shown as 180388626433), and `hasValue` and `value` below |
| any struct of at most 8 bytes, as `Point(3, 4)` | its bytes as one number, no type name |
| a property | `<Total>k__BackingField` |
| a boxed `decimal` | nothing but its type |
| a list, a dictionary | their internals |
| `string`, numbers, `char`, tuples, arrays | as one would write them |
