// What a type's author wrote for a debugger to show, [DebuggerDisplay("Order {Id}, {Total}")], read without running code in the target
// (finding 163). A name in the braces is read when it is a field, or a property whose getter only returns one, which its instructions say:
// every auto-property is so. A template with any other name, a call or an expression is given as it is written, not filled in: that takes
// running the program's code, and looking at a variable never does.
//
// PRECONDITION: process synchronized.

using System.Reflection.Metadata;
using System.Text;

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class DisplayInspector
{
    private const int FunctionGetILCode = 6;           // ICorDebugFunction
    private const int CodeGetSize = 6;                 // ICorDebugCode
    private const int CodeGetCode = 8;
    // IMetaDataImport (cor.h vtable order)
    private const int FindField = 28;
    private const int GetMemberRefProps = 31;
    private const int GetFieldProps = 57;
    private const int GetCustomAttributeByName = 60;

    /// <summary>A piece of a template: text as it stands, or what was between braces, without its format.</summary>
    internal readonly record struct Piece(string Text, bool IsExpression, bool WithoutQuotes);

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    private static nint Out(nint pUnk, int slot)
    {
        nint outPtr;
        return ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pUnk, slot))(pUnk, &outPtr) < 0 ? 0 : outPtr;
    }

    /// <summary>The filled-in display of <paramref name="pValue"/>, or else its template as it is written; both null for a type without one.</summary>
    public static (string? Text, string? Template) Read(nint pValue)
    {
        if (TemplateOf(pValue) is not { } own) return (null, null);
        var text = new StringBuilder();
        foreach (Piece piece in Pieces(own.Template))
        {
            if (!piece.IsExpression) { text.Append(piece.Text); continue; }
            if (Fill(pValue, piece, own.Depth) is not { } filled) return (null, own.Template);
            text.Append(filled);
        }
        return (text.ToString(), null);
    }

    /// <summary>The template on the value's type or its nearest base that has one, and how many bases away that is.</summary>
    internal static (string Template, int Depth)? TemplateOf(nint pValue) => MemberResolver.Up<(string, int)?>(pValue, level =>
    {
        nint data; uint length;
        fixed (char* name = "System.Diagnostics.DebuggerDisplayAttribute")
            if (((delegate* unmanaged[Cdecl]<nint, uint, char*, nint*, uint*, int>)Slot(level.Import, GetCustomAttributeByName))(level.Import, level.Token, name, &data, &length) != 0) return null;
        var blob = new BlobReader((byte*)data, (int)length);
        return length > 2 && blob.ReadUInt16() == 1 && blob.ReadSerializedString() is { } template ? (template, level.Depth) : null;
    });

    /// <summary>A template in its pieces. A backslash takes a brace as text; after an expression's last comma its format, of which <c>nq</c>
    /// (no quotes) and <c>d</c> (decimal) are known. An expression with another format is left with it, so that no name is found for it.</summary>
    internal static List<Piece> Pieces(string template)
    {
        var pieces = new List<Piece>();
        var text = new StringBuilder();
        for (int i = 0; i < template.Length; i++)
        {
            if (template[i] == '\\' && i + 1 < template.Length && template[i + 1] is '{' or '}' or '\\') { text.Append(template[++i]); continue; }
            int end = template[i] == '{' ? template.IndexOf('}', i) : -1;
            if (end < 0) { text.Append(template[i]); continue; }
            if (text.Length > 0) pieces.Add(new Piece(text.ToString(), false, false));
            text.Clear();
            string expression = template[(i + 1)..end];
            int comma = expression.LastIndexOf(',');
            string format = comma < 0 ? "" : expression[(comma + 1)..].Trim();
            pieces.Add(new Piece((format is "nq" or "d" ? expression[..comma] : expression).Trim(), true, format == "nq"));
            i = end;
        }
        if (text.Length > 0) pieces.Add(new Piece(text.ToString(), false, false));
        return pieces;
    }

    /// <summary>A value as it stands in a display: a text in quotes unless told otherwise, an enum by its member's name, an object by its
    /// type.</summary>
    internal static string Write(ArgumentValue v, bool withoutQuotes)
        => v.IsNull ? "null"
            : v.StringValue is { } text ? (withoutQuotes ? text : $"\"{text}\"")
            : v.EnumMember ?? (v.RawValue is { } raw ? ValueText.Of(raw) : v.Count is { } count ? $"Count = {ValueText.Of(count)}" : $"{{{v.TypeName ?? "?"}}}");

    private static string? Fill(nint pValue, Piece piece, int from)
    {
        string[] names = piece.Text.Split('.');
        nint at = pValue;
        try
        {
            for (int i = names[0] == "this" && names.Length > 1 ? 1 : 0; i < names.Length; i++)
            {
                if (i == names.Length - 1 && Variables.TryReadLength(at, names[i], out ArgumentValue length)) return Write(length, piece.WithoutQuotes);
                nint next = ReadMember(at, names[i], at == pValue ? from : 0);
                if (at != pValue) RuntimeNavigation.Release(at);
                at = next;
                if (at == 0) return null;
            }
            ArgumentValue v = at == pValue ? default : Variables.ReadValue(at);
            return v.IsAvailable ? Write(v, piece.WithoutQuotes) : null;
        }
        finally { if (at != 0 && at != pValue) RuntimeNavigation.Release(at); }
    }

    /// <summary>The member as C# finds it from the type <paramref name="from"/> bases away, OWNED, or 0 when it takes a call. In a type nearer
    /// than that one only an override is that member, as in <see cref="MemberResolver.Find"/>.</summary>
    internal static nint ReadMember(nint pValue, string name, int from)
    {
        if (name.Length == 0) return 0;
        (string Field, int Depth)? found = MemberResolver.Up<(string, int)?>(pValue, level =>
        {
            if (level.Depth >= from && HasField(level, name)) return (name, level.Depth);
            (uint getter, _, bool isOverride) = MemberResolver.MethodNamed(level, "get_" + name);
            if (getter == 0 || level.Depth < from && !isOverride) return null;
            return (FieldReturnedBy(level, getter) ?? "", level.Depth);
        });
        return found is { Field.Length: > 0 } field ? FieldEnumerator.GetFieldValueByName(pValue, field.Field, field.Depth) : 0;
    }

    private static bool HasField(MemberResolver.Level level, string name)
    {
        uint field;
        fixed (char* pName = name)
            return ((delegate* unmanaged[Cdecl]<nint, uint, char*, nint, uint, uint*, int>)Slot(level.Import, FindField))(level.Import, level.Token, pName, 0, 0, &field) == 0;
    }

    // ldarg.0, ldfld, ret; compiled for debugging a getter with a body has a nop before and a local variable between.
    private static string? FieldReturnedBy(MemberResolver.Level level, uint getter)
    {
        nint function = Eval.GetFunction(level.Module, getter);
        if (function == 0) return null;
        nint code = Out(function, FunctionGetILCode);
        RuntimeNavigation.Release(function);
        if (code == 0) return null; // abstract, or the runtime's own
        byte* il = stackalloc byte[16];
        uint size = 0, read = 0;
        try
        {
            if (((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(code, CodeGetSize))(code, &size) < 0 || size is not (7 or 12 or 13)
                || ((delegate* unmanaged[Cdecl]<nint, uint, uint, uint, byte*, uint*, int>)Slot(code, CodeGetCode))(code, 0, size, 16, il, &read) < 0 || read != size) return null;
        }
        finally { RuntimeNavigation.Release(code); }
        var body = new ReadOnlySpan<byte>(il, (int)size);
        int at = body[0] == 0x00 ? 1 : 0;
        if (body.Length < at + 7 || body[at] != 0x02 || body[at + 1] != 0x7B) return null;
        if (!body[(at + 6)..].SequenceEqual<byte>([0x2A]) && !body[(at + 6)..].SequenceEqual<byte>([0x0A, 0x2B, 0x00, 0x06, 0x2A])) return null;
        return FieldName(level.Import, BitConverter.ToUInt32(body.Slice(at + 2, 4)));
    }

    // Of a generic type, and of a base in another module, the instruction names the field by reference.
    private static string? FieldName(nint pImport, uint token)
    {
        char* name = stackalloc char[256];
        uint declaring, chars = 0, attributes, signatureLength, constantType, constantChars;
        nint signature, constant;
        int hr = (token >> 24) == 0x04
            ? ((delegate* unmanaged[Cdecl]<nint, uint, uint*, char*, uint, uint*, uint*, nint*, uint*, uint*, nint*, uint*, int>)Slot(pImport, GetFieldProps))
                (pImport, token, &declaring, name, 256, &chars, &attributes, &signature, &signatureLength, &constantType, &constant, &constantChars)
            : ((delegate* unmanaged[Cdecl]<nint, uint, uint*, char*, uint, uint*, nint*, uint*, int>)Slot(pImport, GetMemberRefProps))
                (pImport, token, &declaring, name, 256, &chars, &signature, &signatureLength);
        return hr < 0 || chars < 2 || chars > 256 ? null : new string(name, 0, (int)chars - 1);
    }
}
