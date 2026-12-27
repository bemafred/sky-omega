namespace SkyOmega.DrHook.Engine;

/// <summary>A handle to a breakpoint armed in a <see cref="DebugSession"/> — the engine assigns
/// monotonically increasing positive ids; <see cref="DebugSession.ListBreakpoints"/> returns these,
/// <see cref="DebugSession.RemoveBreakpoint"/> takes one. Subtyped by what the breakpoint binds to
/// (a source line, a function entry, or nothing yet) rather than carrying optional fields, so MCP-layer list /
/// remove-by-key flows pattern-match on the concrete kind.</summary>
public abstract record BreakpointInfo(int Id)
{
    /// <summary>The runtime may optimize the code it stands in, as it does a Release build's. A hot method can then be built into its callers, and a breakpoint
    /// in it is not hit there: fewer hits than expected, or none, do not say that the code did not run (finding 174).</summary>
    public bool MayBeOptimized { get; init; }

    /// <summary>The runtime has compiled its method, once at least, with no place for it (<see cref="StopReason.BreakpointWithoutPlace"/>).</summary>
    public bool WithoutPlace { get; init; }
}

/// <summary>A breakpoint armed at a source <c>(<see cref="FilePath"/>, <see cref="Line"/>)</c> via
/// <see cref="DebugSession.SetBreakpointAtLine"/>. <see cref="ModuleSubstring"/> is the substring the
/// caller used to disambiguate the target module. <see cref="BoundLine"/> is the line a hit stops on: the first line at
/// or after <see cref="Line"/> that has code, so a breakpoint on a blank or comment line binds to the next statement.</summary>
public sealed record LineBreakpointInfo(int Id, string ModuleSubstring, string FilePath, int Line, int BoundLine)
    : BreakpointInfo(Id);

/// <summary>A breakpoint armed at the entry of <see cref="TypeName"/>.<see cref="MethodName"/>. Set by name
/// (<see cref="DebugSession.SetFunctionBreakpoint"/>), it stands at every method the name fits, <see cref="Methods"/>, and
/// <see cref="TypeName"/> is as much of the type as was given, empty for a bare name. Set for one method of a known module
/// (<see cref="DebugSession.SetBreakpoint"/>), <see cref="ModuleSubstring"/> is what the caller called that module, and
/// <see cref="Methods"/> is empty.</summary>
public sealed record FunctionBreakpointInfo(int Id, string ModuleSubstring, string TypeName, string MethodName)
    : BreakpointInfo(Id)
{
    /// <summary>The methods it stands at, such as <c>Shop.Program.Parse(text)</c>.</summary>
    public IReadOnlyList<string> Methods { get; init; } = Array.Empty<string>();

    /// <summary>The function as it was named.</summary>
    public string Function => TypeName.Length == 0 ? MethodName : $"{TypeName}.{MethodName}";
}

/// <summary>A source breakpoint that has not bound: no loaded module's PDB has code at or after <see cref="Line"/> in a
/// file that <see cref="FilePath"/> names. It binds when a module built from that file loads, and becomes a
/// <see cref="LineBreakpointInfo"/>; a path no module has never binds. Set by
/// <see cref="DebugSession.SetBreakpointAtLine(string, int, BreakpointPolicy?)"/>, which cannot tell a module not loaded
/// yet from a wrong path.</summary>
public sealed record PendingLineBreakpointInfo(int Id, string FilePath, int Line)
    : BreakpointInfo(Id);
