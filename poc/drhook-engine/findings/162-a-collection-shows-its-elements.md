# Finding 162 — a collection shows its elements

2026-12-26, omega. The plan's step 2, second part, after [finding 160](160-values-read-as-what-they-are.md).

## What is shown now

| Value | Before | Now |
|---|---|---|
| `List<T>` | `_items`, `_size`, `_version` | `[0]`, `[1]`, … |
| `Dictionary<TKey, TValue>` | ten internal fields | `["tea"] = 12.5`, `[5]`, `[Friday (5)]`: by the key |
| the same, with a key that is no single value | the same | `[#0]`, the entry, with `key` and `value` |
| `HashSet<T>` | internal fields | `[#0]`, `[#1]`: by place, since a set has no index |

Each of these, and an array, has its `count`. The internal fields are not listed any more, and `drhook_expand` still reaches them by name (`_items`).

The elements are read from the collections' own fields. No code runs in the target, unlike the display proxies an IDE uses. The fields belong to the runtime and could change in a
later .NET; `ValuesShownTest` would fail then, and other collections, and types derived from these, show their fields as before.

## An element past those shown

64 elements are shown. For an array of numbers, asking for `[150]` answered "has no child '[150]'", which was false: the names were compared with the 64 shown. The name is now looked
up itself, and the reply to `drhook_expand` has the node's own `value`, `typeName` and `count`.

A dictionary's key is searched for entry by entry, since DrHook does not know the hash code the program gives it. In a dictionary of 100,000 entries on omega, a reply that searched 10,000 of
them took 1.7 s, for about three searches. The search ends at 10,000 entries, and a reply that did not find the key says so.

## In conditions

`list.Count == 3` failed before, because the evaluation of a generic type's getter is not built. The `Count` of these three, and the `Length` of an array and a text, are now read
without an evaluation. Other properties of generic types still fail.
