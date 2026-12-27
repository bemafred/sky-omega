// The C# compiler keeps many of a program's variables in types and fields it makes itself, and names them so that no program can: an async method's
// local `said` is the field `<said>5__2`. The names are its own, but debuggers are built on them, and the compiler's source keeps them for that:
// GeneratedNameKind.cs, GeneratedNameParser.cs and GeneratedNames.cs in dotnet/roslyn, src/Compilers/CSharp/Portable/Symbols/Synthesized.

using System.Globalization;

namespace SkyOmega.DrHook.Engine;

/// <summary>A name the C# compiler has made, <c>&lt;said&gt;5__2</c>: the one the program's author wrote (<see cref="Of"/>, empty when it stands for nothing of
/// theirs), what it was made for (<see cref="Kind"/>), and the number at its end (0 when there is none).</summary>
internal readonly record struct CompilerName(char Kind, string Of, int Number)
{
    /// <summary>A field for the program's <c>this</c>, <c>&lt;&gt;4__this</c>.</summary>
    public const char This = '4';
    /// <summary>A field for a local of an async method or an iterator, <c>&lt;said&gt;5__2</c>.</summary>
    public const char Local = '5';
    /// <summary>A local or a field that holds a closure, <c>CS$&lt;&gt;8__locals0</c> or <c>&lt;&gt;8__1</c>.</summary>
    public const char HoldsClosure = '8';
    /// <summary>A closure: the class or struct of the variables that lambdas and local functions share with the method around them, <c>&lt;&gt;c__DisplayClass5_1</c>.</summary>
    public const char Closure = 'c';
    /// <summary>The class or struct that runs an async method or an iterator, <c>&lt;SellAsync&gt;d__3</c>.</summary>
    public const char StateMachine = 'd';
    /// <summary>What a query expression hands from one clause to the next, <c>&lt;&gt;h__TransparentIdentifier0</c>.</summary>
    public const char QueryVariables = 'h';
    /// <summary>The field of an anonymous type's property, <c>&lt;Total&gt;i__Field</c>.</summary>
    public const char AnonymousProperty = 'i';
    /// <summary>The field of an auto-property, <c>&lt;Name&gt;k__BackingField</c>.</summary>
    public const char AutoProperty = 'k';
    /// <summary>The field of a primary constructor's parameter, <c>&lt;name&gt;P</c>.</summary>
    public const char PrimaryParameter = 'P';

    /// <summary><paramref name="name"/> read as one of the compiler's, or null when it is an author's.</summary>
    public static CompilerName? Parse(string? name)
    {
        int open = name is null ? -1 : name.StartsWith("CS$<", StringComparison.Ordinal) ? 3 : name.StartsWith('<') ? 0 : -1;
        if (open < 0) return null;

        // The name inside can have brackets of its own: <<Main>$>d__0.
        int close = open, depth = 0;
        do depth += name![close] switch { '<' => 1, '>' => -1, _ => 0 };
        while (depth > 0 && ++close < name.Length);
        if (depth > 0 || close + 1 >= name.Length || name[close + 1] is not (>= '1' and <= '9' or >= 'a' and <= 'z' or PrimaryParameter)) return null;

        int number = name.LastIndexOf("__", StringComparison.Ordinal);
        return new CompilerName(name[close + 1], name[(open + 1)..close],
            number > close && int.TryParse(name.AsSpan(number + 2), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : 0);
    }
}
