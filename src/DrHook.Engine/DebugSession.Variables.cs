// A frame's variables, by the names the program's author gave them. The one list that everything with a variable's name uses: what is shown, expanded and
// evaluated, a condition's and a logpoint's names, and the name of a lock that a thread waits for.

using SkyOmega.DrHook.Engine.Interop;

namespace SkyOmega.DrHook.Engine;

public sealed partial class DebugSession
{
    private enum VariableScope { Argument, Local, Captured }

    // Value is OWNED by whoever holds the variable, and 0 when it cannot be read here, as in optimized code that no longer keeps it.
    private readonly record struct FrameVariable(string Name, VariableScope Scope, nint Value);

    // How many arguments are looked for in a frame whose method's metadata cannot be read.
    private const int MaxArgumentsWithoutNames = 16;

    /// <summary>The arguments of the frame at the current stop: <c>this</c>, the program's own, and the declared parameters. In an async method and an iterator
    /// they are those of the method as it is written, and in a lambda and a local function <c>this</c> is that of the method around it, when it uses
    /// it (finding 173). An argument without a name in the metadata is <c>argN</c>. When <paramref name="depth"/> &gt; 0, an object has ONE level of its
    /// fields or elements in <see cref="ArgumentValue.Fields"/>; deeper ones are read on demand by <see cref="Expand"/>, not by recursion: the eager
    /// walk of many levels faulted in the runtime's unwinder at scale (ADR-007). Valid only while stopped.</summary>
    /// <remarks><paramref name="thread"/> and <paramref name="frame"/> choose another thread, by the operating system's id, and
    /// another of its frames (ADR-018); by default the stop's own thread and its newest frame.</remarks>
    public IReadOnlyList<ArgumentValue> GetArguments(int depth = 0, int? thread = null, int frame = 0)
    {
        List<ArgumentValue> arguments = new();
        ReadVariables(nameof(GetArguments), null, arguments, depth, thread, frame);
        return arguments;
    }

    /// <summary>The named locals in scope at the frame's position (finding 161), an async method's and an iterator's as those of any other method, and the
    /// variables of the method around that a lambda or a local function uses, which are <see cref="LocalValue.Captured"/> (finding 173). One not
    /// assigned yet has its type's zero. The names are the module's Portable PDB's: without one there are none. <paramref name="depth"/> as in
    /// <see cref="GetArguments"/>. Valid only while stopped.</summary>
    /// <remarks><paramref name="thread"/> and <paramref name="frame"/> choose as in <see cref="GetArguments"/>.</remarks>
    public IReadOnlyList<LocalValue> GetLocals(int depth = 0, int? thread = null, int frame = 0)
    {
        List<LocalValue> locals = new();
        ReadVariables(nameof(GetLocals), locals, null, depth, thread, frame);
        return locals;
    }

    // Both kinds with one walk of the frame, for a condition; null for a kind that is not asked for.
    private void ReadVariables(string operation, List<LocalValue>? locals, List<ArgumentValue>? arguments, int depth, int? thread, int frame)
    {
        RefuseUnlessStopped(operation);
        using ChosenThread chosen = Choose(thread);
        if (depth > MaxInspectionDepth)
        {
            _sink.OnAnomaly(new EngineAnomaly(
                DateTimeOffset.UtcNow, AnomalyKind.DepthClamped, "mcp-request", operation,
                Observed: $"depth={depth} requested",
                Expected: $"depth <= {MaxInspectionDepth}",
                Context: new Dictionary<string, string> { ["requested"] = depth.ToString(System.Globalization.CultureInfo.InvariantCulture), ["clamped"] = MaxInspectionDepth.ToString(System.Globalization.CultureInfo.InvariantCulture) }));
            depth = MaxInspectionDepth;
        }
        foreach (FrameVariable variable in VariablesOf(chosen.Pointer, frame))
        {
            bool argument = variable.Scope == VariableScope.Argument;
            ArgumentValue v = default; // one that cannot be read here: it has no type
            if (variable.Value != 0)
            {
                try { if (argument ? arguments is not null : locals is not null) v = Variables.ReadShown(variable.Value, depth); }
                finally { RuntimeNavigation.Release(variable.Value); }
            }
            if (argument) arguments?.Add(v with { Name = variable.Name });
            else locals?.Add(new LocalValue(variable.Name, v.ElementType, v.RawValue, v.StringValue, v.Fields, v.HasChildren, v.TypeName, v.EnumMember, v.Count,
                v.Display, v.DisplayTemplate, v.EnumMembers, variable.Scope == VariableScope.Captured));
        }
    }

    /// <summary>The immediate children, one level, of the variable <paramref name="name"/> after walking down <paramref name="path"/>: names of fields, or
    /// <c>[i]</c> for an element. Each call reads one bounded level, so an object graph of any size can be looked through. Empty when the variable
    /// is not there, the path leads nowhere, or its value has no children. What the compiler has made is found by its own name too: the frame's
    /// first argument, <c>arg0</c>, and a local such as <c>CS$&lt;&gt;8__locals0</c>. Valid only while stopped.</summary>
    /// <remarks><paramref name="thread"/> and <paramref name="frame"/> choose as in <see cref="GetArguments"/>.</remarks>
    public IReadOnlyList<FieldValue> Expand(string name, IReadOnlyList<string> path, int? thread = null, int frame = 0)
    {
        RefuseUnlessStopped(nameof(Expand));
        nint value = OwnedValueAt(name, path, thread, frame);
        if (value == 0) return Array.Empty<FieldValue>();
        try { return Variables.ImmediateChildren(value); }
        finally { RuntimeNavigation.Release(value); }
    }

    /// <summary>The value itself at the end of <paramref name="path"/> from the variable <paramref name="name"/>, found as by <see cref="Expand"/>,
    /// or null when there is none. Valid only while stopped.</summary>
    /// <remarks><paramref name="thread"/> and <paramref name="frame"/> choose as in <see cref="GetArguments"/>.</remarks>
    public ArgumentValue? ReadAt(string name, IReadOnlyList<string> path, int? thread = null, int frame = 0)
    {
        RefuseUnlessStopped(nameof(ReadAt));
        nint value = OwnedValueAt(name, path, thread, frame);
        if (value == 0) return null;
        try { return Variables.ReadShown(value); }
        finally { RuntimeNavigation.Release(value); }
    }

    private nint OwnedValueAt(string name, IReadOnlyList<string> path, int? thread, int frame)
    {
        using ChosenThread chosen = Choose(thread);
        return Variables.Walk(OwnedValueOf(chosen.Pointer, name, frame), path);
    }

    // The variable's value, OWNED by the caller, or 0.
    private nint OwnedValueOf(nint thread, string name, int frame = 0)
    {
        nint found = 0;
        bool there = false;
        foreach (FrameVariable variable in VariablesOf(thread, frame))
            if (!there && variable.Name == name) (there, found) = (true, variable.Value);
            else if (variable.Value != 0) RuntimeNavigation.Release(variable.Value);
        if (there || FrameAt(thread, frame) is not { } of) return found;

        if (name.StartsWith("arg", StringComparison.Ordinal) && int.TryParse(name.AsSpan(3), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index))
            return Variables.GetActiveFrameArgumentValue(thread, index, frame);
        foreach (LocalName local in LocalNamesOf(of, frame))
            if (local.Name == name) return Variables.GetActiveFrameLocalValue(thread, local.Slot, frame);
        return 0;
    }

    private static FrameInfo? FrameAt(nint thread, int frame)
    {
        List<FrameInfo> frames = Frames.WalkManagedFrames(thread);
        return frame >= 0 && frame < frames.Count ? frames[frame] : null;
    }

    private IReadOnlyList<LocalName> LocalNamesOf(FrameInfo of, int frame) =>
        of.ModulePath.Length == 0 || (of.Token >> 24) != 0x06 ? [] : SymbolsFor(of.ModulePath)?.GetLocalNames(of.Token, of.IlOffset, frame > 0) ?? [];

    // A frame's argument names: `this` and the declared parameters, from the method's metadata. Empty for a frame of no such method.
    private IReadOnlyList<string> ArgumentNamesOf(FrameInfo of)
    {
        if (of.ModulePath.Length == 0 || (of.Token >> 24) != 0x06) return [];
        IReadOnlyList<string> names = MethodMetadata.ArgumentNames(of.ModulePath, of.Token);
        // Single-file/bundled module: the assembly has no on-disk PE for the file-based reader,
        // so read the parameter names from the LOADED module's metadata (IMetaDataImport).
        if (names.Count > 0 || File.Exists(of.ModulePath)) return names;
        nint pModule = RuntimeNavigation.FindModule(_pProcess, of.ModulePath);
        if (pModule == 0) return names;
        try { return MetadataResolver.ArgumentNames(pModule, (uint)of.Token); }
        finally { RuntimeNavigation.Release(pModule); }
    }

    /// <summary>The variables of a thread's frame as its author wrote them, each once, their values OWNED by the caller. The compiler keeps many of them in
    /// objects it makes (finding 173), and this looks into those, by the rules of the compiler's own evaluator (<c>CompilationContext.GetDisplayClassVariables</c>
    /// in dotnet/roslyn).
    /// <list type="bullet">
    /// <item>An async method and an iterator run in a state machine's method. Its fields stand for the frame: the parameters by their own names,
    /// the locals as <c>&lt;said&gt;5__2</c>, <c>this</c> as <c>&lt;&gt;4__this</c>.</item>
    /// <item>Variables that lambdas and local functions share with the method around them are in a closure. In that method a local holds it, and
    /// what it has of a parameter is the parameter from then on: the argument itself keeps its first value. In a lambda it is <c>this</c>, and a
    /// local function gets it as an argument without a name.</item>
    /// <item>A query's later clauses get the earlier ones' variables in one object.</item>
    /// </list></summary>
    private List<FrameVariable> VariablesOf(nint thread, int frame)
    {
        if (FrameAt(thread, frame) is not { } of) return [];
        var own = new List<FrameVariable>(); // the arguments first
        var handed = new List<nint>();       // closures, and what a query hands on: they hold variables of the method around
        IReadOnlyList<string> names = ArgumentNamesOf(of);
        for (int i = 0; i < (names.Count > 0 ? names.Count : MaxArgumentsWithoutNames); i++)
        {
            nint value = Variables.GetActiveFrameArgumentValue(thread, i, frame);
            if (value == 0 && names.Count == 0) break;
            string name = i < names.Count ? names[i] : "";
            if (name is "" or "this" ? MadeAs(value) == CompilerName.Closure : CompilerName.Parse(name)?.Kind == CompilerName.QueryVariables) handed.Add(value);
            else own.Add(new FrameVariable(name.Length > 0 ? name : $"arg{i}", VariableScope.Argument, value));
        }
        int arguments = own.Count;
        foreach (LocalName local in LocalNamesOf(of, frame))
            own.Add(new FrameVariable(local.Name, VariableScope.Local, Variables.GetActiveFrameLocalValue(thread, local.Slot, frame)));

        // A state machine's fields in the place of its method's `this`.
        if (own is [{ Name: "this", Value: var machine }, ..] && MadeAs(machine) == CompilerName.StateMachine)
        {
            own.RemoveAt(0);
            arguments--;
            List<(string Name, nint Value)> fields = FieldsWithin(machine);
            RuntimeNavigation.Release(machine);
            IReadOnlyList<bool?> inScope = SymbolsFor(of.ModulePath)?.HoistedLocalsInScope(of.Token, of.IlOffset, frame > 0) ?? [];
            // The scopes are by number. In an optimized build a local and a closure can have one number, and the scope there is then one of the two's: which is
            // not told, and a field that later locals use again would be shown under the first one's name. So such a local is left out.
            HashSet<int> ambiguous = fields.Select(f => CompilerName.Parse(f.Name)).Where(m => m is { Kind: CompilerName.Local or CompilerName.HoldsClosure })
                .GroupBy(m => m!.Value.Number).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();
            foreach ((string name, nint value) in fields)
            {
                CompilerName? made = CompilerName.Parse(name);
                bool certain = made is { } m && !ambiguous.Contains(m.Number), outside = certain && made!.Value.Number is var n and > 0 && n <= inScope.Count && inScope[n - 1] == false;
                if (made is null) own.Insert(arguments++, new FrameVariable(name, VariableScope.Argument, value));
                else if (made is { Kind: CompilerName.This } && MadeAs(value) == CompilerName.Closure) handed.Add(value);
                else if (made is { Kind: CompilerName.This }) (own, arguments) = ([new FrameVariable("this", VariableScope.Argument, value), .. own], arguments + 1);
                else if (made is { Kind: CompilerName.Local, Of: var local } && certain && !outside) own.Add(new FrameVariable(local, VariableScope.Local, value));
                else if (made is { Kind: CompilerName.HoldsClosure } && !outside) own.Add(new FrameVariable(name, certain ? VariableScope.Local : VariableScope.Argument, value));
                else RuntimeNavigation.Release(value);
            }
        }

        // Those around first: a closure of this method's own can hold them in turn, and each is opened once.
        var opened = new HashSet<string>(StringComparer.Ordinal);
        List<FrameVariable> around = Opened(handed, VariableScope.Captured, opened);
        var written = new List<FrameVariable>();
        foreach (FrameVariable variable in own)
        {
            char? made = CompilerName.Parse(variable.Name)?.Kind;
            if (made is null) written.Add(variable);
            else if (made == CompilerName.HoldsClosure)
                foreach (FrameVariable shared in Opened([variable.Value], VariableScope.Local, opened))
                    if (written.FindIndex(v => v.Name == shared.Name) is var argument and >= 0)
                    {
                        if (written[argument].Value != 0) RuntimeNavigation.Release(written[argument].Value);
                        written[argument] = written[argument] with { Value = shared.Value };
                    }
                    else if (variable.Scope == VariableScope.Local) written.Add(shared);
                    else RuntimeNavigation.Release(shared.Value); // of a closure whose scope is not known only the parameters are certain: they are in scope everywhere
            else if (variable.Value != 0) RuntimeNavigation.Release(variable.Value);
        }
        foreach (FrameVariable captured in around)
            if (written.Exists(v => v.Name == captured.Name)) RuntimeNavigation.Release(captured.Value); // a name of the method's own hides the one around it
            else if (captured.Name == "this") written.Insert(0, captured with { Scope = VariableScope.Argument });
            else written.Add(captured);
        return written;
    }

    // The variables in closures, and in what a query hands on, and in those they hold in turn, the nearest first. Each type is opened once: one
    // method's frame has one of each. The values, OWNED, are released here.
    private static List<FrameVariable> Opened(List<nint> values, VariableScope scope, HashSet<string> opened)
    {
        var variables = new List<FrameVariable>();
        var toOpen = new Queue<nint>(values);
        while (toOpen.TryDequeue(out nint value))
        {
            if (value == 0) continue;
            if (Variables.TypeNameOf(value) is { } type && opened.Add(type))
                foreach ((string field, nint of) in FieldsWithin(value))
                {
                    CompilerName? made = CompilerName.Parse(field);
                    string name = field;
                    if (made is { Kind: CompilerName.AnonymousProperty, Of: var property }) made = CompilerName.Parse(name = property);
                    if (made is null) variables.Add(new FrameVariable(name, scope, of));
                    else if (made is { Kind: CompilerName.HoldsClosure or CompilerName.QueryVariables } || made is { Kind: CompilerName.This } && MadeAs(of) == CompilerName.Closure) toOpen.Enqueue(of);
                    else if (made is { Kind: CompilerName.This }) variables.Add(new FrameVariable("this", scope, of));
                    else RuntimeNavigation.Release(of);
                }
            RuntimeNavigation.Release(value);
        }
        return variables;
    }

    // What the compiler made the value's type for, or null when it is a type of a program's.
    private static char? MadeAs(nint value) => value == 0 ? null : CompilerName.Parse(Variables.TypeNameOf(value))?.Kind;

    // The fields of an object, or of the struct a `ref` refers to; `value` stays its holder's.
    private static List<(string Name, nint Value)> FieldsWithin(nint value)
    {
        nint within = Variables.ReferredTo(value);
        try { return FieldEnumerator.OwnedFields(within != 0 ? within : value).ToList(); }
        finally { if (within != 0) RuntimeNavigation.Release(within); }
    }
}
