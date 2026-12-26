# Finding 164 — a condition names an enum's member

2026-12-26, omega. The plan's step 2, fourth part, after [finding 163](163-a-type-shows-itself-as-its-author-wrote.md).

A condition had to say `day == 5`. It can now say `day == DayOfWeek.Friday`, as the program does, with any comparison and on either side.

DrHook reads the members of an enum's type with each value of it, since it shows `Friday (5)`. The name in a condition is looked up among those of the value it is compared with, so no type is
searched for in the program and no code runs.

| Written | Beside a `System.DayOfWeek` |
|---|---|
| `DayOfWeek.Friday`, `System.DayOfWeek.Friday` | the member |
| `DayOfWeek.Fridy` | a fault that lists the members there are |
| `Colour.Red` | a fault: the value is a `System.DayOfWeek`, not a `Colour` |
| `5` | the number, as before |

A fault stops the program at the breakpoint and says what is wrong. The condition does not count as false. Two enums of different types are not compared, as in C#; before, their numbers were.

A `T?` without a value equals no member. A log message writes an enum as every other reply does, `Friday (5)`, where it wrote the number.

An enum declared inside another type has only its own name in the runtime's metadata: `Kind`, not `Visit.Kind`. Both are accepted in a condition. DrHook cannot tell two such enums of the same name
apart.
