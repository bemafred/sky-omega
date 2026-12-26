// Read a stack frame's argument values (ADR-006 Phase 2, inspection 5b). At a stop, QI the
// active frame to ICorDebugILFrame, read each argument as an ICorDebugValue, get its
// CorElementType, and — for a generic (primitive) value — copy its bits via
// ICorDebugGenericValue.GetValue. Raw V-table on the slots; QI is used for the two derived
// interfaces (ILFrame, GenericValue), which fails GRACEFULLY (null) if an IID is wrong — unlike
// a raw slot call on the wrong vtable, so no crash risk. Validated by probe 15.
//
// PRECONDITION: process synchronized. v1 reads ARGUMENTS (live at method entry); locals need PDB
// names (deferred). Object references report their element type with a null raw value (no
// dereference yet).

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class Variables
{
    // IIDs verified against dotnet/runtime src/coreclr/inc/cordebug.idl (not guessed — a wrong
    // value fails QI gracefully, but these are authoritative).
    private static readonly Guid IID_ICorDebugILFrame = new("03E26311-4F76-11D3-88C6-006097945418");
    private static readonly Guid IID_ICorDebugGenericValue = new("CC7BCAF8-8A68-11D2-983C-0000F808342D");
    private static readonly Guid IID_ICorDebugReferenceValue = new("CC7BCAF9-8A68-11D2-983C-0000F808342D");

    private static readonly Guid IID_ICorDebugBoxValue = new("CC7BCAFC-8A68-11D2-983C-0000F808342D");

    private const int BoxValueGetObject = 9;     // ICorDebugBoxValue (Value 3-6, HeapValue 7-8, GetObject 9)
    private const int ILFrameGetLocalVariable = 14; // ICorDebugILFrame (GetIP11, SetIP12, EnumLocals13, GetLocalVariable14)
    private const int ILFrameGetArgument = 16;   // ICorDebugILFrame (ILFrame methods after ICorDebugFrame 3-10: GetIP11..GetArgument16)
    private const int ValueGetType = 3;          // ICorDebugValue
    private const int ValueGetSize = 4;          // ICorDebugValue (GetType3, GetSize4, GetAddress5, CreateBreakpoint6)
    private const int GenericValueGetValue = 7;  // ICorDebugGenericValue (after ICorDebugValue 3-6)
    private const int ReferenceValueDereference = 10; // ICorDebugReferenceValue (Value 3-6, HeapValue 7-9, Dereference 10)

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    private static nint QueryInterface(nint pUnk, Guid iid)
    {
        var qi = (delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pUnk, 0);
        nint result;
        return qi(pUnk, &iid, &result) < 0 ? 0 : result;
    }

    /// <summary>Read up to <paramref name="maxArgs"/> arguments of the stopped thread's frame at <paramref name="frameIndex"/>, by default its active one.
    /// <paramref name="argNames"/> is the ordered source name per argument index (index 0 is
    /// <c>this</c> for an instance method) from <see cref="MethodMetadata.ArgumentNames"/>; an index
    /// past its end or with an empty name falls back to a positional <c>argN</c> so the value is never
    /// nameless. A declared parameter that cannot be read here is given without a value
    /// (<see cref="ArgumentValue.IsAvailable"/>). When <paramref name="depth"/> &gt; 0, object-typed args have their
    /// <see cref="ArgumentValue.Fields"/> populated by walking instance fields (finding 48 / probe 39).</summary>
    public static List<ArgumentValue> ReadActiveFrameArguments(nint pThread, IReadOnlyList<string> argNames, int maxArgs, int depth = 0, int frameIndex = 0)
    {
        List<ArgumentValue> args = new();
        if (pThread == 0) return args;

        nint frame = Frames.FrameAt(pThread, frameIndex);
        if (frame == 0) return args;
        try
        {
            nint ilFrame = QueryInterface(frame, IID_ICorDebugILFrame);
            if (ilFrame == 0) return args; // not an IL frame
            try
            {
                var getArgument = (delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(ilFrame, ILFrameGetArgument);
                for (uint i = 0; i < (uint)maxArgs; i++)
                {
                    nint value;
                    if (getArgument(ilFrame, i, &value) < 0 || value == 0)
                    {
                        // Only the declared parameters tell an argument that cannot be read from the end of the list: in
                        // optimized code both are CORDBG_E_IL_VAR_NOT_AVAILABLE (0x80131304). Taking the first for the end
                        // left out every argument after it (dogfood, 2026-12-22).
                        if (i >= (uint)argNames.Count) break;
                        args.Add(new ArgumentValue(0, null, Name: argNames[(int)i].Length > 0 ? argNames[(int)i] : $"arg{i}"));
                        continue;
                    }
                    try
                    {
                        ArgumentValue v = ReadShown(value);
                        string name = ((int)i < argNames.Count && argNames[(int)i].Length > 0) ? argNames[(int)i] : $"arg{i}";
                        args.Add(v with { Name = name, Fields = v.HasChildren ? GetChildren(value, v.ElementType, depth) : null });
                    }
                    finally { RuntimeNavigation.Release(value); }
                }
            }
            finally { RuntimeNavigation.Release(ilFrame); }
        }
        finally { RuntimeNavigation.Release(frame); }
        return args;
    }

    /// <summary>Read the named locals of the stopped thread's frame at <paramref name="frameIndex"/>, by default its active one. <paramref name="names"/>
    /// (slot → name, from the PDB) drives which slots are read; each is fetched via
    /// <c>ICorDebugILFrame.GetLocalVariable</c>@14 and its value decoded like an argument. A local
    /// not available at the current IL offset surfaces with a null raw value. When
    /// <paramref name="depth"/> &gt; 0, object-typed locals have their <see cref="LocalValue.Fields"/>
    /// populated by walking instance fields (finding 48 / probe 39).</summary>
    public static List<LocalValue> ReadActiveFrameLocals(nint pThread, IReadOnlyList<LocalName> names, int depth = 0, int frameIndex = 0)
    {
        List<LocalValue> locals = new();
        if (pThread == 0 || names.Count == 0) return locals;

        nint frame = Frames.FrameAt(pThread, frameIndex);
        if (frame == 0) return locals;
        try
        {
            nint ilFrame = QueryInterface(frame, IID_ICorDebugILFrame);
            if (ilFrame == 0) return locals;
            try
            {
                var getLocal = (delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(ilFrame, ILFrameGetLocalVariable);
                foreach (LocalName name in names)
                {
                    nint value;
                    if (getLocal(ilFrame, (uint)name.Slot, &value) < 0 || value == 0)
                    {
                        locals.Add(new LocalValue(name.Name, 0, null)); // not available at this offset
                        continue;
                    }
                    try
                    {
                        ArgumentValue v = ReadShown(value);
                        IReadOnlyList<FieldValue>? children = v.HasChildren ? GetChildren(value, v.ElementType, depth) : null;
                        locals.Add(new LocalValue(name.Name, v.ElementType, v.RawValue, v.StringValue, children, v.HasChildren, v.TypeName, v.EnumMember, v.Count, v.Display, v.DisplayTemplate, v.EnumMembers));
                    }
                    finally { RuntimeNavigation.Release(value); }
                }
            }
            finally { RuntimeNavigation.Release(ilFrame); }
        }
        finally { RuntimeNavigation.Release(frame); }
        return locals;
    }

    /// <summary>Dispatch by element type to the right child-rendering inspector:
    /// CLASS/OBJECT → <see cref="FieldEnumerator"/>; SZARRAY/ARRAY → <see cref="ArrayInspector"/>;
    /// strings render via <c>StringValue</c> (no children); other kinds return null.
    /// Centralizes recursion so a field whose value is an array (or an element whose value is an
    /// object) Just Works without each inspector knowing about the others.</summary>
    internal static IReadOnlyList<FieldValue>? GetChildren(nint pValue, int elementType, int depth)
    {
        if (pValue == 0 || depth <= 0) return null;
        nint inner = ValueWithin(pValue, elementType);
        if (inner != 0)
        {
            try { return GetChildren(inner, OutInt(inner, ValueGetType), depth); }
            finally { RuntimeNavigation.Release(inner); }
        }
        // CLASS / OBJECT / VALUETYPE all enumerate instance fields. A value type's ICorDebugValue
        // supports ICorDebugObjectValue directly (no deref), so GetFields handles structs + spans
        // the same way it handles objects (ADR-013 adds VALUETYPE).
        if (elementType == 0x12 /* CLASS */ && CollectionInspector.Elements(pValue) is { } elements) return elements;
        if (elementType == 0x12 /* CLASS */ || elementType == 0x1C /* OBJECT */ || elementType == 0x11 /* VALUETYPE */)
            return FieldEnumerator.GetFields(pValue, depth);
        if (elementType == 0x14 /* ARRAY */ || elementType == 0x1D /* SZARRAY */)
            return ArrayInspector.TryReadElements(pValue, depth);
        return null;
    }

    /// <summary>True if a value of this CorElementType has navigable children (an object or array) —
    /// the cheap, no-walk basis for <c>HasChildren</c>. A null reference still reports true; an
    /// expand of it simply yields no children (graceful), avoiding an extra deref per node.</summary>
    internal static bool IsExpandable(int elementType)
        => elementType is 0x12 /* CLASS */ or 0x1C /* OBJECT */ or 0x14 /* ARRAY */ or 0x1D /* SZARRAY */
                       or 0x11 /* VALUETYPE (struct/span) */ or 0x10 /* BYREF (ref T) */;

    /// <summary>The active frame's local at <paramref name="slot"/> as an OWNED value pointer the
    /// caller releases — for passing as a func-eval argument (e.g. <c>this</c>). 0 if unavailable.</summary>
    public static nint GetActiveFrameLocalValue(nint pThread, int slot, int frameIndex = 0)
    {
        if (pThread == 0) return 0;
        nint frame = Frames.FrameAt(pThread, frameIndex);
        if (frame == 0) return 0;
        try
        {
            nint ilFrame = QueryInterface(frame, IID_ICorDebugILFrame);
            if (ilFrame == 0) return 0;
            try
            {
                var getLocal = (delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(ilFrame, ILFrameGetLocalVariable);
                nint value;
                return getLocal(ilFrame, (uint)slot, &value) < 0 ? 0 : value; // kept — caller releases
            }
            finally { RuntimeNavigation.Release(ilFrame); }
        }
        finally { RuntimeNavigation.Release(frame); }
    }

    /// <summary>The active frame's argument at <paramref name="index"/> as an OWNED value pointer the
    /// caller releases (arg 0 is <c>this</c> for an instance method). 0 if unavailable.</summary>
    public static nint GetActiveFrameArgumentValue(nint pThread, int index, int frameIndex = 0)
    {
        if (pThread == 0) return 0;
        nint frame = Frames.FrameAt(pThread, frameIndex);
        if (frame == 0) return 0;
        try
        {
            nint ilFrame = QueryInterface(frame, IID_ICorDebugILFrame);
            if (ilFrame == 0) return 0;
            try
            {
                var getArgument = (delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)Slot(ilFrame, ILFrameGetArgument);
                nint value;
                return getArgument(ilFrame, (uint)index, &value) < 0 ? 0 : value; // kept — caller releases
            }
            finally { RuntimeNavigation.Release(ilFrame); }
        }
        finally { RuntimeNavigation.Release(frame); }
    }

    /// <summary>Lazy navigation: from the active frame's local <paramref name="slot"/>, walk down
    /// <paramref name="path"/> (child node names — field names or "[i]" array indices) and return the
    /// leaf's immediate children, ONE level. Bounded by path length + one level; never the multi-level
    /// eager walk that faulted in coreclr's unwinder at scale (ADR-007). PRECONDITION: synchronized.</summary>
    public static IReadOnlyList<FieldValue> ExpandLocalChildren(nint pThread, int slot, IReadOnlyList<string> path, int frameIndex = 0)
        => ExpandFrom(GetActiveFrameLocalValue(pThread, slot, frameIndex), path);

    /// <summary>Lazy navigation from argument <paramref name="argIndex"/> (0 = <c>this</c>); see
    /// <see cref="ExpandLocalChildren"/>.</summary>
    public static IReadOnlyList<FieldValue> ExpandArgumentChildren(nint pThread, int argIndex, IReadOnlyList<string> path, int frameIndex = 0)
        => ExpandFrom(GetActiveFrameArgumentValue(pThread, argIndex, frameIndex), path);

    // Walk an OWNED root value down a path of child names — releasing each parent as we descend — then
    // read the leaf's immediate children. One node + one level per step: the lazy substitute for the
    // eager recursion. The root and every intermediate are released here; the returned list is detached.
    private static IReadOnlyList<FieldValue> ExpandFrom(nint value, IReadOnlyList<string> path)
    {
        value = Walk(value, path);
        if (value == 0) return Array.Empty<FieldValue>();
        try { return ImmediateChildren(value); }
        finally { RuntimeNavigation.Release(value); }
    }

    /// <summary>The value at the end of <paramref name="path"/> from an OWNED root, which is released here, OWNED too, or 0 when a name on the way
    /// is not there. By its name an element is found also past those that are shown.</summary>
    internal static nint Walk(nint value, IReadOnlyList<string> path)
    {
        for (int i = 0; i < path.Count && value != 0; i++)
        {
            nint child = GetChildValueByName(value, path[i]);
            RuntimeNavigation.Release(value);
            value = child;
        }
        return value;
    }

    // One navigation step: "[i]" or "[i,j]" → that array element; otherwise → the named field. Returns an OWNED
    // value the caller releases (0 if absent). The field/array inspectors QI the right interface and
    // fail gracefully on a type mismatch, so this is safe to call on any value.
    private static nint GetChildValueByName(nint pValue, string name)
    {
        if (pValue == 0 || string.IsNullOrEmpty(name)) return 0;
        nint inner = ValueWithin(pValue, OutInt(pValue, ValueGetType));
        if (inner != 0)
        {
            try { return GetChildValueByName(inner, name); }
            finally { RuntimeNavigation.Release(inner); }
        }
        if (name.Length >= 2 && name[0] == '[' && name[^1] == ']')
        {
            if (CollectionInspector.ElementByName(pValue, name) is var element and not 0) return element;
            string[] written = name[1..^1].Split(',');
            int[] indices = new int[written.Length];
            for (int d = 0; d < written.Length; d++)
                if (!int.TryParse(written[d], System.Globalization.NumberStyles.AllowLeadingSign | System.Globalization.NumberStyles.AllowLeadingWhite, System.Globalization.CultureInfo.InvariantCulture, out indices[d])) return 0;
            return ArrayInspector.GetElementValueByIndex(pValue, indices);
        }
        return FieldEnumerator.GetFieldValueByName(pValue, name);
    }

    // The value that this one only carries, OWNED by the caller, or 0 when it is a value itself: what a ref refers to (e.g. `this` in a
    // struct's method, ADR-013), what is in a box, and the value of a T? that has one. A reader of the program means that value.
    private static nint ValueWithin(nint pValue, int elementType)
    {
        if (ReferredTo(pValue, elementType) is var target and not 0) return target;
        if (elementType == 0x11 /* VALUETYPE */ && IsNullable(ValueTypeInspector.Read(pValue, elementType).TypeName) && StructValue.Field(pValue, "hasValue") is true)
            return FieldEnumerator.GetFieldValueByName(pValue, "value");
        return 0;
    }

    /// <summary>An OWNED value, or in its place what it carries when it is a <c>ref</c> or a box, on whose type a member is looked up; and for
    /// <paramref name="ofNullable"/> the value of a <c>T?</c>, whose own members are then out of reach.</summary>
    internal static nint Unwrapped(nint value, bool ofNullable)
    {
        while (value != 0)
        {
            int elementType = OutInt(value, ValueGetType);
            nint inner = ofNullable ? ValueWithin(value, elementType) : ReferredTo(value, elementType);
            if (inner == 0) break;
            RuntimeNavigation.Release(value);
            value = inner;
        }
        return value;
    }

    private static nint ReferredTo(nint pValue, int elementType)
    {
        if (elementType == 0x10 /* BYREF */) return DerefByRef(pValue);
        if (elementType is 0x12 /* CLASS */ or 0x1C /* OBJECT */)
        {
            nint target = DerefByRef(pValue); // 0 for a null reference
            if (target == 0) return 0;
            nint box = QueryInterface(target, IID_ICorDebugBoxValue);
            RuntimeNavigation.Release(target);
            if (box == 0) return 0;
            try { return OutPtr(box, BoxValueGetObject); }
            finally { RuntimeNavigation.Release(box); }
        }
        return 0;
    }

    private static bool IsNullable(string? typeName) => typeName is not null && typeName.StartsWith("System.Nullable<", StringComparison.Ordinal);

    // Dereference a BYREF (ref T) one level to its target — an OWNED pointer the caller releases
    // (0 if not a reference). ADR-013: makes a ref-struct method's `this` and other byrefs navigable.
    private static nint DerefByRef(nint pValue)
    {
        nint refVal = QueryInterface(pValue, IID_ICorDebugReferenceValue);
        if (refVal == 0) return 0;
        try { return OutPtr(refVal, ReferenceValueDereference); }
        finally { RuntimeNavigation.Release(refVal); }
    }

    /// <summary>D3 (ADR-013): read a <c>Span&lt;T&gt;</c> / <c>ReadOnlySpan&lt;T&gt;</c> member directly
    /// from its backing field instead of func-eval'ing the getter. A ref struct cannot be passed as a
    /// func-eval receiver — the runtime cannot box it as the getter's <c>this</c> argument — so a getter
    /// call faults (the <c>conditionError</c> that blocked <c>value.Length &gt; 1000</c> in the Mercury
    /// ADR-050 hunt). Only field-backed span members are served here (<c>.Length</c> → the <c>_length</c>
    /// field); any other member or receiver returns false so the caller falls back to the func-eval path
    /// (which still serves reference receivers and ordinary getters). A byref receiver (a ref-struct
    /// method's <c>this</c>) is dereferenced one level first. Returns an OWNED-free <paramref name="result"/>
    /// (the field value is read and released here).
    /// The same goes for an array's and a string's <c>.Length</c>, and the <c>.Count</c> of a list, a dictionary and a set, whose getters are
    /// not callable by the plain evaluation or need none (finding 162). PRECONDITION: process synchronized.</summary>
    internal static bool TryReadLength(nint pValue, string memberName, out ArgumentValue result)
    {
        if (TryReadSpanMember(pValue, memberName, out result)) return true;
        if (pValue == 0 || memberName is not ("Length" or "Count")) return false;
        ArgumentValue v = ReadValue(pValue);
        int? length = memberName == "Count" ? (v.TypeName?.EndsWith("[]", StringComparison.Ordinal) == true ? null : v.Count)
            : v.StringValue is { } text ? text.Length : v.TypeName?.EndsWith("[]", StringComparison.Ordinal) == true ? v.Count : null;
        if (length is not { } n) return false;
        result = new ArgumentValue(0x08, n);
        return true;
    }

    private static bool TryReadSpanMember(nint pValue, string memberName, out ArgumentValue result)
    {
        result = default;
        if (pValue == 0) return false;

        string? field = SpanBackingField(memberName);
        if (field is null) return false; // cheap early-out: not a field-backed span member

        // A ref struct `this` arrives as a BYREF — deref one level to the struct value itself.
        nint owned = 0;
        nint target = pValue;
        if (OutInt(pValue, ValueGetType) == 0x10 /* BYREF */)
        {
            owned = DerefByRef(pValue);
            if (owned == 0) return false;
            target = owned;
        }
        try
        {
            int elementType = OutInt(target, ValueGetType);
            if (elementType != 0x11 /* VALUETYPE */) return false; // spans are value types
            if (!IsSpan(target, elementType)) return false;

            nint fieldValue = FieldEnumerator.GetFieldValueByName(target, field);
            if (fieldValue == 0) return false;
            try { result = ReadValue(fieldValue); return result.RawValue is not null; }
            finally { RuntimeNavigation.Release(fieldValue); }
        }
        finally { if (owned != 0) RuntimeNavigation.Release(owned); }
    }

    // The backing field for a span member that can be read without a getter call. Span<T> and
    // ReadOnlySpan<T> store their length in `_length`; both the `.Length` property and the `_length`
    // field name itself map to it. Null for any other member.
    private static string? SpanBackingField(string memberName) => memberName switch
    {
        "Length" or "_length" => "_length",
        _ => null,
    };

    // True if pValue's runtime type is System.Span<T> or System.ReadOnlySpan<T> (a value-type ref
    // struct). Resolves the runtime type name via the shared ValueTypeInspector (metadata reads only —
    // no value-byte copy, safe for large value types per ADR-014).
    private static bool IsSpan(nint pValue, int elementType)
    {
        string? typeName = ValueTypeInspector.Read(pValue, elementType).TypeName;
        return typeName is not null
            && (typeName.StartsWith("System.ReadOnlySpan<", StringComparison.Ordinal)
                || typeName.StartsWith("System.Span<", StringComparison.Ordinal));
    }

    // The immediate children (one level) of a value, dispatched by its element type. Reuses the
    // one-level GetChildren; null (a non-expandable leaf) collapses to an empty list.
    private static IReadOnlyList<FieldValue> ImmediateChildren(nint pValue)
        => GetChildren(pValue, ReadValue(pValue).ElementType, 1) ?? Array.Empty<FieldValue>();

    /// <summary>A value to be shown: with what its type's <c>[DebuggerDisplay]</c> says of it, when it is no value of its own. A collection has
    /// its count and its elements instead.</summary>
    internal static ArgumentValue ReadShown(nint pValue)
    {
        ArgumentValue v = ReadValue(pValue);
        if (!v.HasChildren || v.Count is not null) return v;
        (string? text, string? template) = DisplayOf(pValue);
        return v with { Display = text, DisplayTemplate = template };
    }

    private static (string? Text, string? Template) DisplayOf(nint pValue)
    {
        nint inner = ValueWithin(pValue, OutInt(pValue, ValueGetType));
        if (inner == 0) return DisplayInspector.Read(pValue);
        try { return DisplayOf(inner); }
        finally { RuntimeNavigation.Release(inner); }
    }

    internal static ArgumentValue ReadValue(nint pValue)
    {
        int elementType = OutInt(pValue, ValueGetType);

        nint inner = ValueWithin(pValue, elementType);
        if (inner != 0)
        {
            try
            {
                ArgumentValue v = ReadValue(inner);
                // Of a T? the declared type; of a box and a ref the value's, which for a primitive is said here: the element type is the reference's.
                string? type = elementType == 0x11 ? ValueTypeInspector.Read(pValue, elementType).TypeName
                    : v.TypeName ?? (v.IsNull ? null : ValueTypeInspector.Read(inner, v.ElementType).TypeName);
                return v with { ElementType = elementType, TypeName = type };
            }
            finally { RuntimeNavigation.Release(inner); }
        }
        if (elementType == 0x11 /* VALUETYPE */) return ReadStruct(pValue);

        object? raw = null;
        nint generic = QueryInterface(pValue, IID_ICorDebugGenericValue);
        if (generic != 0)
        {
            try
            {
                // CHECKED read (ADR-014). GenericValue.GetValue copies the WHOLE value's bytes into the
                // buffer; a generic-value QI succeeds even for a multi-field VALUETYPE (a ref struct like
                // Span<T> / BindingTable). The buffer is one 8-byte long, so a value larger than 8 bytes
                // overflowed the stack — a layout-dependent corruption that crashed the engine (the
                // BindingTable.EnsureStringCapacity inspection abort; ADR-014 / crash report 040558). So
                // SIZE the value first (ICorDebugValue.GetSize is a metadata read — it does NOT copy) and
                // only read when it fits the buffer. Primitives and enums (<= 8 bytes) still read; a large
                // value type renders via its fields with a null raw — the read is checked, never a leap.
                uint size = ValueSize(pValue);
                if (size != 0 && size <= sizeof(long))
                {
                    long buffer = 0; // pre-zeroed: a 4-byte value lands in the low half on little-endian
                    var getValue = (delegate* unmanaged[Cdecl]<nint, void*, int>)Slot(generic, GenericValueGetValue);
                    if (getValue(generic, &buffer) >= 0) raw = ReifyPrimitive(elementType, buffer);
                }
            }
            finally { RuntimeNavigation.Release(generic); }
        }

        // Reference-string rendering (finding 44 / probe 35) — cheap on misses (one or two QIs).
        string? stringValue = StringInspector.TryRead(pValue, out string? text) ? text : null;

        // Runtime type name + null-ness for reference / value-type values — the substrate source for a view to
        // render an object as its type (e.g. `{Worker}`) and a null reference as `null` rather than a bare
        // placeholder (ADR-012 dogfood, 2026-06-27). Only for expandable kinds carrying neither a primitive
        // nor a string value (objects, arrays, structs). Metadata + flag reads only — no value-byte copy, so
        // safe for large value types (ADR-014). A null reference is then NOT expandable.
        bool hasChildren = IsExpandable(elementType);
        string? typeName = null;
        int? count = null;
        if (hasChildren && raw is null && stringValue is null)
        {
            ValueTypeInspector.TypeInfo info = ValueTypeInspector.Read(pValue, elementType);
            if (info.IsNullReference) hasChildren = false;
            else
            {
                typeName = info.TypeName;
                count = elementType is 0x14 or 0x1D ? ArrayInspector.CountOf(pValue) : CollectionInspector.CountOf(pValue, typeName);
            }
        }

        return new ArgumentValue(elementType, raw, stringValue, null, hasChildren, "", typeName, Count: count);
    }

    // A struct: its value when it is one to its reader, else its type, to be expanded into its fields. Never its bytes as one number, which
    // is what a struct of at most 8 bytes was shown as (finding 160).
    private static ArgumentValue ReadStruct(nint pValue)
    {
        string? typeName = ValueTypeInspector.Read(pValue, 0x11).TypeName;
        if (IsNullable(typeName)) return new ArgumentValue(0x11, null, TypeName: typeName); // without a value: ValueWithin found none
        if (StructValue.Read(pValue, typeName) is { } value) return new ArgumentValue(0x11, value, TypeName: typeName);
        if (StructValue.Field(pValue, "value__") is { } number) // an enum's one field
            return new ArgumentValue(0x11, number, TypeName: typeName, EnumMember: FieldEnumerator.EnumMemberName(pValue, number, out var members), EnumMembers: members);
        return new ArgumentValue(0x11, null, HasChildren: true, TypeName: typeName);
    }

    /// <summary>Reify the raw 8-byte buffer returned by <c>ICorDebugGenericValue.GetValue</c> as a
    /// boxed CLR primitive whose runtime type matches the CorElementType. The expression compiler
    /// in <see cref="SkyOmega.DrHook.Engine.Expressions.CSharpCondition"/> reads
    /// <see cref="ArgumentValue.RawValue"/> as the typed source for <c>Expression.Constant</c>
    /// and operator nodes, so this is the single point where the substrate enforces type
    /// fidelity end-to-end — instead of flattening every primitive to <c>long</c> at the leaf
    /// and re-typing it under interpretation. Unknown / non-primitive element types fall back
    /// to boxed <see cref="long"/> so the raw bit pattern remains observable.</summary>
    internal static object ReifyPrimitive(int elementType, long buffer) => elementType switch
    {
        0x02 /* BOOLEAN */ => buffer != 0,
        0x03 /* CHAR    */ => (char)buffer,
        0x04 /* I1      */ => (sbyte)buffer,
        0x05 /* U1      */ => (byte)buffer,
        0x06 /* I2      */ => (short)buffer,
        0x07 /* U2      */ => (ushort)buffer,
        0x08 /* I4      */ => (int)buffer,
        0x09 /* U4      */ => (uint)buffer,
        0x0A /* I8      */ => buffer,
        0x0B /* U8      */ => (ulong)buffer,
        0x0C /* R4      */ => BitConverter.Int32BitsToSingle((int)buffer),
        0x0D /* R8      */ => BitConverter.Int64BitsToDouble(buffer),
        0x18 /* I       */ => (IntPtr)buffer,
        0x19 /* U       */ => (UIntPtr)(ulong)buffer,
        _                  => buffer
    };

    private static nint OutPtr(nint pUnk, int slot)
    {
        nint outPtr;
        return ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pUnk, slot))(pUnk, &outPtr) < 0 ? 0 : outPtr;
    }

    private static int OutInt(nint pUnk, int slot)
    {
        int value;
        return ((delegate* unmanaged[Cdecl]<nint, int*, int>)Slot(pUnk, slot))(pUnk, &value) < 0 ? 0 : value;
    }

    // ICorDebugValue.GetSize — the instance size in bytes of the value's type. A metadata read (no
    // value copy), so it is safe to call on any value, including a large ref struct. 0 on failure,
    // which the checked read in ReadValue treats as "don't copy".
    private static uint ValueSize(nint pValue)
    {
        uint size;
        return ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(pValue, ValueGetSize))(pValue, &size) < 0 ? 0 : size;
    }
}
