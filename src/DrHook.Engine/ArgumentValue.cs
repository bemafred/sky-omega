namespace SkyOmega.DrHook.Engine;

/// <summary>One argument of a stack frame. <see cref="ElementType"/> is the raw CorElementType
/// code (e.g. 0x08 = I4, 0x0A = I8, 0x12 = Class). <see cref="RawValue"/> holds the CLR-typed
/// boxed primitive — <see cref="int"/> for I4, <see cref="long"/> for I8, <see cref="bool"/> for
/// BOOLEAN, <see cref="double"/> for R8, etc. — and is null for object references and other
/// non-generic values. The boxed type matches the CorElementType so an expression compiler can
/// translate identifiers into typed <see cref="System.Linq.Expressions.Expression"/> leaves
/// without per-evaluator type-juggling. <see cref="StringValue"/> carries the rendered contents
/// when the value is a reference to a <c>System.String</c> (finding 44 / probe 35); null for
/// non-strings. <see cref="Fields"/> holds ONE level of children (immediate fields/elements) when
/// the caller requested <c>depth &gt; 0</c> and this value is an object/array; null otherwise.
/// <see cref="HasChildren"/> flags an object/array node as expandable — navigate deeper one bounded
/// level at a time via <see cref="DebugSession.Expand"/> (lazy; the eager multi-level walk
/// faulted in the runtime's unwinder at scale, ADR-007). <see cref="Name"/> is the argument's source
/// name — the declared parameter name from the method's metadata <c>Param</c> table, or <c>this</c>
/// for an instance method's receiver (via <see cref="MethodMetadata.ArgumentNames"/>); empty when the
/// value is a bare carrier (an eval result or a raw value read) or no metadata resolves, in which
/// case a consumer supplies a positional <c>argN</c> fallback. <see cref="TypeName"/> is the runtime
/// type name of an object / array / value-type reference (e.g. <c>Worker</c>, <c>System.Exception</c>),
/// resolved from metadata via <c>ICorDebugValue2.GetExactType</c>; null for primitives, strings, and
/// null references — it lets a view render an object as its type rather than a bare placeholder.
/// A struct that is one value to its reader (<c>decimal</c>, the dates, <c>Guid</c>, an enum's number) has that value
/// as <see cref="RawValue"/>, of the CLR type of the same name, and its type's name; so have a <c>T?</c> that has one, a
/// boxed value and what a <c>ref</c> refers to (finding 160). <see cref="EnumMember"/> is the name of an enum's number,
/// null when its type has none for it. <see cref="Count"/> is the number of elements of an array, a list, a dictionary or a set.
/// <see cref="Display"/> is the text that the type's <c>[DebuggerDisplay]</c> gives, when it takes no running of the program's code;
/// otherwise <see cref="DisplayTemplate"/> is that attribute's template, as it is written (finding 163).
/// <see cref="EnumMembers"/> are the members of an enum's type, for a condition that names one (finding 164).</summary>
public readonly record struct ArgumentValue(
    int ElementType,
    object? RawValue,
    string? StringValue = null,
    IReadOnlyList<FieldValue>? Fields = null,
    bool HasChildren = false,
    string Name = "",
    string? TypeName = null,
    string? EnumMember = null,
    int? Count = null,
    string? Display = null,
    string? DisplayTemplate = null,
    IReadOnlyList<(string Name, object Number)>? EnumMembers = null)
{
    /// <summary>The same value as a child called <paramref name="name"/>.</summary>
    internal FieldValue AsChild(string name) => new(name, ElementType, RawValue, StringValue, null, HasChildren, TypeName, EnumMember, Count, Display, DisplayTemplate);

    /// <summary>False for a declared parameter the runtime cannot read at this point, as in optimized code that no longer
    /// keeps it: it has no type (<see cref="ElementType"/> 0) and no value, which is not a null.</summary>
    public bool IsAvailable => ElementType != 0;

    /// <summary>Whether this is a null: a reference to nothing, or a <c>T?</c> without a value.</summary>
    public bool IsNull => ElementType is 0x0E or 0x10 or 0x11 or 0x12 or 0x14 or 0x15 or 0x1C or 0x1D && RawValue is null && StringValue is null && !HasChildren && (TypeName is null || ElementType == 0x11);
}

/// <summary>A named local variable at a stop: its source name (from the PDB) plus the same
/// CorElementType + CLR-typed boxed primitive + optional rendered string content + optional
/// fields as <see cref="ArgumentValue"/>. <see cref="RawValue"/> is null for object references
/// and locals not available at the current IL offset; otherwise its runtime type matches
/// <see cref="ElementType"/> (I4 → int, R8 → double, BOOLEAN → bool, …).
/// <see cref="StringValue"/> is null for non-strings; <see cref="Fields"/> holds ONE level of
/// children when <see cref="DebugSession.GetLocals"/> was called with <c>depth &gt; 0</c> and the
/// local is an object/array. <see cref="HasChildren"/> flags it as expandable — go deeper via
/// <see cref="DebugSession.Expand"/> (lazy navigation, ADR-007). <see cref="Captured"/>: it is a variable of the method around, which this
/// lambda, local function or query clause uses (finding 173).</summary>
public readonly record struct LocalValue(
    string Name,
    int ElementType,
    object? RawValue,
    string? StringValue = null,
    IReadOnlyList<FieldValue>? Fields = null,
    bool HasChildren = false,
    string? TypeName = null,
    string? EnumMember = null,
    int? Count = null,
    string? Display = null,
    string? DisplayTemplate = null,
    IReadOnlyList<(string Name, object Number)>? EnumMembers = null,
    bool Captured = false)
{
    /// <summary>False for a local the runtime cannot read at this point; see <see cref="ArgumentValue.IsAvailable"/>.</summary>
    public bool IsAvailable => ElementType != 0;

    /// <summary>Whether this is a null: a reference to nothing, or a <c>T?</c> without a value.</summary>
    public bool IsNull => ElementType is 0x0E or 0x10 or 0x11 or 0x12 or 0x14 or 0x15 or 0x1C or 0x1D && RawValue is null && StringValue is null && !HasChildren && (TypeName is null || ElementType == 0x11);
}

/// <summary>An instance field on an object value. Same shape as <see cref="LocalValue"/> — a
/// name + CLR-typed boxed primitive + optional rendered string + a <see cref="HasChildren"/> flag.
/// <see cref="RawValue"/>'s boxed type matches <see cref="ElementType"/>. <see cref="Fields"/> is
/// null in the lazy model (one level per read); when <see cref="HasChildren"/> is set, expand this
/// node on demand via <see cref="DebugSession.Expand"/> rather than walking eagerly (ADR-007). <see cref="Hidden"/>: its author marked it <c>[DebuggerBrowsable(Never)]</c>.</summary>
public readonly record struct FieldValue(
    string Name,
    int ElementType,
    object? RawValue,
    string? StringValue = null,
    IReadOnlyList<FieldValue>? Fields = null,
    bool HasChildren = false,
    string? TypeName = null,
    string? EnumMember = null,
    int? Count = null,
    string? Display = null,
    string? DisplayTemplate = null,
    bool Hidden = false)
{
    /// <summary>Whether this is a null: a reference to nothing, or a <c>T?</c> without a value.</summary>
    public bool IsNull => ElementType is 0x0E or 0x10 or 0x11 or 0x12 or 0x14 or 0x15 or 0x1C or 0x1D && RawValue is null && StringValue is null && !HasChildren && (TypeName is null || ElementType == 0x11);
}

/// <summary>Read-only snapshot of a stop's inspectable state, passed to a conditional-breakpoint
/// predicate. A C#-expression front end (e.g. a Roslyn walker) resolves identifiers against this.</summary>
public interface IEvalContext
{
    /// <summary>Named local variables of the active frame at the stop.</summary>
    IReadOnlyList<LocalValue> Locals { get; }

    /// <summary>Argument values of the active frame at the stop (arg 0 is <c>this</c> for instance methods).</summary>
    IReadOnlyList<ArgumentValue> Arguments { get; }
}
