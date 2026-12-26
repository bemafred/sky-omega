# Finding 166 — a condition follows members of members, and calls a text's methods

2026-12-26, omega. The plan's step 2, fifth part, after [finding 164](164-an-enums-member-by-its-name.md).

A condition read one member of a variable, `order.Name`. It now follows as many as there are, and answers for a text.

| Written | What happens |
|---|---|
| `order.Customer.Name == "Ada"`, `this.Id == 3`, `ex.InnerException.Message` | each member is read from the value before it |
| `order.Customer?.Name == null` | a null before `?.` ends the chain as null, as in C# |
| `order.Customer.Name` with `Customer` null | a fault: `'order.Customer' is null, so it has no 'Name'` |
| `order.Customer.Nam` | a fault: `'order.Customer' has no 'Nam' that can be read` |
| `order.Broken` whose getter throws | a fault with the exception's type |
| `name.StartsWith("A")` | worked out by DrHook on the text it has read |
| `name?.StartsWith("A")` with `name` null | a fault, neither true nor false; `== true` says which |

A field, and a getter that only returns one, is read and runs nothing. Any other getter in the chain is called, each with the 10 s of ADR-020.

A text's methods run no code in the target: `StartsWith`, `EndsWith`, `Contains`, `Equals`, `IndexOf`, `Trim`, `ToUpper`, `ToLower`, the two `…Invariant`, `Length`, `string.IsNullOrEmpty` and
`string.IsNullOrWhiteSpace`. Where a `StringComparison` can be given it can be given here. **Without one the comparison is ordinal**, and the case is changed as `Invariant` does it. The program's own `StartsWith("A")` goes by its
culture, so the two can differ for a text where the culture matters. Any other method, on a text or an object, is a fault that says what there is.

## Found on the way

- A null in a chain has a type too, the declared one, and its getter was found and called on the null. It is now asked for null before any call.
- A text in quotes inside a log message's `{…}` was refused, since DrHook doubled its quotes: `{name == "x"}` never worked. It does now.
- The breakpoints beside one whose condition calls code were lost: [finding 167](167-breakpoints-on-one-line.md).

Not built: a member without `this.` before it, an element (`list[0]`), a cast.
