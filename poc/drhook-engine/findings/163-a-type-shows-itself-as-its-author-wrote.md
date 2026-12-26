# Finding 163 — a type shows itself as its author wrote, and looking runs no code

2026-12-26, omega. The plan's step 2, third part, after [finding 162](162-a-collection-shows-its-elements.md).

A type can say how a debugger shows it: `[DebuggerDisplay("Order {Id}, {Total}")]`. An IDE runs the program's code to fill that in, each time the variable is seen. DrHook does not: looking
at a variable runs none of the program's code unless asked.

## How much can be read without running code

The templates in .NET 10.0.16's own library (`Microsoft.NETCore.App`), 252 of them:

| What the template's names are | Templates |
|---|---|
| fields and auto-properties | 33 |
| also properties whose getter only returns a field | 31 |
| other getters | 169 |
| calls and expressions, as `{GetDebuggerDisplay(),nq}` | 19 |

So 64 of 252 can be filled in by reading. A getter that only returns a field is known by its instructions (`ldarg.0`, `ldfld`, `ret`, and the longer form that a debug build gives a getter with a
body); every auto-property is one. In .NET's library the other three quarters need a call.

## What is shown

| | In the reply |
|---|---|
| a template that can be read | `display`, beside the fields |
| any other | `displayNotEvaluated`: the template as it is written |
| the same, asked for with `evaluateDisplay` | `display`, or `displayFailed` with the reason |
| members marked `[DebuggerBrowsable(Never)]` | one line with their number and names; each is reached by its name |

An evaluation runs on the stopped thread within 10 s in all. An exception is told by its type. Code that does not return is aborted, and the session is where it was. What DrHook evaluates is a
chain of properties and methods without arguments; it says so of any other expression.

A name is the member that C# finds from the type that has the attribute. An override in a derived type is that member. A new member of the same name is another one, and the base's is shown.

The compiler marks fields `[DebuggerBrowsable(Never)]` too: those of auto-properties and of events in debug builds, and an anonymous type's. For the first and the last the property's own mark
counts, and an event's field is shown. The first look through the live server found the anonymous type: it said `[…2 hidden by the type: <X>i__Field, <Y>i__Field]`, which its author had not
asked for. Its fields are now `X` and `Y`, and a primary constructor's parameter goes by its name, not `<name>P`.

## Generic types and structs

A getter of a generic type was refused by the runtime: the call needs the type's arguments, which `ICorDebugEval2.CallParameterizedFunction` takes. All calls of members go that way now, so a
condition works on a generic type's property. A getter that only returns a field is read there too and not called, and a field can be named.

## Not done

The attribute's `Name` and `Type`, `[DebuggerDisplay]` given to an assembly for another type, `RootHidden` (such a member is shown as any other), and `[DebuggerTypeProxy]`, whose objects
exist only once code has run. Collections keep their count and elements instead of a display.
