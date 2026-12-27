// The instance fields of an object value, one level of them — the engine half of drhook_locals.
// Chain: QI ICorDebugValue2 → GetExactType@3 → ICorDebugType loop via GetBase@7. At each Type
// level: GetClass@4 → (module, mdTypeDef); the fields via IMetaDataImport.EnumFields@20 +
// GetFieldProps@57 (name only); each field's value via ICorDebugObjectValue.GetFieldValue@8 with
// the level's class; render via Variables.ReadShown.
//
// Inherited fields surface because GetBase walks the hierarchy — same primitive as
// MemberResolver (probe 37) and ExceptionInspector (probe 38). System.Object's internal fields
// (m_handle, etc.) ARE enumerated here; consumers can filter by name if they want a cleaner view.
//
// Slots verified from cordebug.idl (ICorDebug*) and cor.h (IMetaDataImport — probe 39 cross-check).
// PRECONDITION: process synchronized (called at a stop).

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class FieldEnumerator
{
    private static readonly Guid IID_ICorDebugValue2          = new("5E0B54E7-D88A-4626-9420-A691E0A78B49");
    private static readonly Guid IID_ICorDebugReferenceValue  = new("CC7BCAF9-8A68-11D2-983C-0000F808342D");
    private static readonly Guid IID_ICorDebugObjectValue     = new("18AD3D6E-B7D2-11D2-BD04-0000F80849BD");
    private static readonly Guid IID_IMetaDataImport          = new("7DAC8207-D3AE-4C75-9B67-92801A497D44");

    private const int Value2GetExactType         = 3;   // ICorDebugValue2
    private const int TypeGetClass               = 4;   // ICorDebugType
    private const int TypeGetBase                = 7;
    private const int ClassGetModule             = 3;   // ICorDebugClass
    private const int ClassGetToken              = 4;
    private const int ReferenceValueDereference  = 10;  // ICorDebugReferenceValue
    private const int ObjectValueGetFieldValue   = 8;   // ICorDebugObjectValue
    private const int ModuleGetMetaDataInterface = 14;  // ICorDebugModule
    // IMetaDataImport (cor.h vtable order)
    private const int CloseEnum     = 3;
    private const int EnumFields    = 20;
    private const int GetFieldProps = 57;
    private const int EnumProperties = 32;
    private const int GetPropertyProps = 58;
    private const int GetCustomAttributeByName = 60;
    private const uint FdStatic     = 0x0010; // CorFieldAttr; a const is static too
    private const uint FdLiteral    = 0x0040; // a const: an enum's member

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    private static nint QueryInterface(nint pUnk, Guid iid)
    {
        var qi = (delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pUnk, 0);
        nint result;
        return qi(pUnk, &iid, &result) < 0 ? 0 : result;
    }

    private static nint Out(nint pUnk, int slot)
    {
        nint outPtr;
        return ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pUnk, slot))(pUnk, &outPtr) < 0 ? 0 : outPtr;
    }

    // An instance field, while the walk stands at it: the pointers are the walk's, and released when it goes on.
    private readonly record struct Field(nint Import, uint Type, uint Token, string Name, nint Object, nint Class, int Level);

    // The instance fields of an object, or of a struct: its own type's, and then those of each type it derives from. None for a value of another
    // kind, a string, an array or a null, so it is safe to ask of any.
    private static IEnumerable<Field> InstanceFields(nint pValue)
    {
        nint type = ExactType(pValue), dereferenced = 0, objectValue = 0;
        try
        {
            // The object is what a reference refers to; a struct, and an object already reached, is one itself.
            objectValue = pValue == 0 ? 0 : QueryInterface(pValue, IID_ICorDebugObjectValue);
            if (objectValue == 0 && type != 0 && QueryInterface(pValue, IID_ICorDebugReferenceValue) is var reference and not 0)
            {
                dereferenced = Out(reference, ReferenceValueDereference);
                RuntimeNavigation.Release(reference);
                if (dereferenced != 0) objectValue = QueryInterface(dereferenced, IID_ICorDebugObjectValue);
            }
            for (int level = 0; type != 0 && objectValue != 0; level++)
            {
                nint klass = Out(type, TypeGetClass), module = klass == 0 ? 0 : Out(klass, ClassGetModule), import = module == 0 ? 0 : GetMetaDataImport(module);
                try
                {
                    uint declaring = import == 0 ? 0 : TypeToken(klass);
                    foreach (uint token in declaring == 0 ? [] : FieldTokens(import, declaring))
                        if (InstanceFieldName(import, token) is { Length: > 0 } name)
                            yield return new Field(import, declaring, token, name, objectValue, klass, level);
                }
                finally
                {
                    if (import != 0) RuntimeNavigation.Release(import);
                    if (module != 0) RuntimeNavigation.Release(module);
                    if (klass != 0) RuntimeNavigation.Release(klass);
                }
                nint baseType = Out(type, TypeGetBase);
                RuntimeNavigation.Release(type);
                type = baseType;
            }
        }
        finally
        {
            if (type != 0) RuntimeNavigation.Release(type);
            if (objectValue != 0) RuntimeNavigation.Release(objectValue);
            if (dereferenced != 0) RuntimeNavigation.Release(dereferenced);
        }
    }

    private static nint ExactType(nint pValue)
    {
        nint value2 = pValue == 0 ? 0 : QueryInterface(pValue, IID_ICorDebugValue2);
        if (value2 == 0) return 0;
        try { return Out(value2, Value2GetExactType); }
        finally { RuntimeNavigation.Release(value2); }
    }

    private static uint TypeToken(nint klass)
    {
        uint token;
        return ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(klass, ClassGetToken))(klass, &token) < 0 ? 0 : token;
    }

    private static List<uint> FieldTokens(nint pImport, uint typeToken)
    {
        var enumFields = (delegate* unmanaged[Cdecl]<nint, nint*, uint, uint*, uint, uint*, int>)Slot(pImport, EnumFields);
        var all = new List<uint>();
        uint* tokens = stackalloc uint[16];
        nint hEnum = 0;
        uint fetched;
        try
        {
            while (enumFields(pImport, &hEnum, typeToken, tokens, 16, &fetched) >= 0 && fetched > 0)
                for (int i = 0; i < fetched; i++) all.Add(tokens[i]);
        }
        finally { ((delegate* unmanaged[Cdecl]<nint, nint, void>)Slot(pImport, CloseEnum))(pImport, hEnum); }
        return all;
    }

    // The field's value, OWNED by the caller, or 0 when it is not available on this object.
    private static nint ValueOf(Field field)
    {
        nint value;
        return ((delegate* unmanaged[Cdecl]<nint, nint, uint, nint*, int>)Slot(field.Object, ObjectValueGetFieldValue))(field.Object, field.Class, field.Token, &value) < 0 ? 0 : value;
    }

    /// <summary>The instance fields of <paramref name="pValue"/>, inherited ones too, by the names their author knows. Each is read ONE level only:
    /// its <see cref="FieldValue.HasChildren"/> says that it can be expanded, and a caller goes deeper on demand. The eager walk of many levels
    /// faulted in coreclr's unwinder at scale (ADR-007). Empty when the value is not an object, so it is safe to ask of any.</summary>
    public static IReadOnlyList<FieldValue> GetFields(nint pValue, int depth)
    {
        if (depth <= 0) return Array.Empty<FieldValue>();
        List<FieldValue> fields = new();
        foreach (Field field in InstanceFields(pValue))
        {
            nint value = ValueOf(field);
            if (value == 0) continue;
            try { fields.Add(Variables.ReadShown(value).AsChild(PropertyOrFieldName(field.Name)) with { Hidden = IsHidden(field.Import, field.Type, field.Token, field.Name) }); }
            finally { RuntimeNavigation.Release(value); }
        }
        return fields;
    }

    /// <summary>The value of one instance field, OWNED by the caller, or 0 when there is none of the name: the metadata's, or the one its author knows.
    /// <paramref name="from"/> is how many of the nearest types to pass by, which may have another field of the name.</summary>
    public static nint GetFieldValueByName(nint pValue, string name, int from = 0)
    {
        if (string.IsNullOrEmpty(name)) return 0;
        foreach (Field field in InstanceFields(pValue))
            if (field.Level >= from && (field.Name == name || PropertyOrFieldName(field.Name) == name)) return ValueOf(field);
        return 0;
    }

    /// <summary>The instance fields by their names in the metadata, each with its value, OWNED by the caller.</summary>
    public static IEnumerable<(string Name, nint Value)> OwnedFields(nint pValue)
    {
        foreach (Field field in InstanceFields(pValue))
            if (ValueOf(field) is var value and not 0) yield return (field.Name, value);
    }

    // The field's name, or "" for a static field, which is no part of the value. The metadata has to say so: for a static field of a struct
    // of 8 bytes the runtime does not refuse GetFieldValue but answers with the struct's own bits (finding 159: TimeSpan.Zero shown as 90
    // minutes).
    private static string InstanceFieldName(nint pImport, uint fieldToken)
    {
        // GetFieldProps(mb, &class, name, cchName, &pchName, &attr, &sig, &cbSig, &cplusType, &value, &pcchValue)
        var getFieldProps = (delegate* unmanaged[Cdecl]<nint, uint, uint*, char*, uint, uint*, uint*, nint*, uint*, uint*, nint*, uint*, int>)Slot(pImport, GetFieldProps);
        uint declClass = 0, pchName = 0, attr = 0, cbSig = 0, cplusType = 0, pcchValue = 0;
        nint sig = 0, value = 0;
        char* nameBuf = stackalloc char[256];
        if (getFieldProps(pImport, fieldToken, &declClass, nameBuf, 256, &pchName, &attr, &sig, &cbSig, &cplusType, &value, &pcchValue) < 0)
            return "";
        if ((attr & FdStatic) != 0) return "";
        int len = pchName > 0 ? (int)pchName - 1 : 0; // -1 strips the trailing nul written by the API
        return len > 0 ? new string(nameBuf, 0, len) : "";
    }

    // Whether its author marked it [DebuggerBrowsable(Never)]. The compiler marks fields so too, of its own accord and only in code compiled for
    // debugging: an auto-property's and an anonymous type's, for which the property is asked, and an event's, which is shown.
    private static bool IsHidden(nint pImport, uint typeToken, uint fieldToken, string field)
    {
        if (PropertyOrFieldName(field) is var property && property != field)
        {
            uint token = PropertyNamed(pImport, typeToken, property);
            return token != 0 && IsNeverBrowsed(pImport, token);
        }
        return IsNeverBrowsed(pImport, fieldToken) && Attribute(pImport, fieldToken, "System.Runtime.CompilerServices.CompilerGeneratedAttribute").Length == 0;
    }

    private static bool IsNeverBrowsed(nint pImport, uint token)
        => Attribute(pImport, token, "System.Diagnostics.DebuggerBrowsableAttribute") is { Length: >= 6 } blob && System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(blob[2..]) == 0 /* Never */;

    // The attribute's blob, of at least its two first bytes, or empty when the member does not have it.
    private static ReadOnlySpan<byte> Attribute(nint pImport, uint token, string attribute)
    {
        nint data; uint length;
        fixed (char* name = attribute)
            return ((delegate* unmanaged[Cdecl]<nint, uint, char*, nint*, uint*, int>)Slot(pImport, GetCustomAttributeByName))(pImport, token, name, &data, &length) == 0 ? new ReadOnlySpan<byte>((void*)data, (int)length) : default;
    }

    private static uint PropertyNamed(nint pImport, uint typeToken, string property)
    {
        var enumProperties = (delegate* unmanaged[Cdecl]<nint, nint*, uint, uint*, uint, uint*, int>)Slot(pImport, EnumProperties);
        var getPropertyProps = (delegate* unmanaged[Cdecl]<nint, uint, uint*, char*, uint, uint*, uint*, nint*, uint*, uint*, nint*, uint*, uint*, uint*, uint*, uint, uint*, int>)Slot(pImport, GetPropertyProps);
        char* name = stackalloc char[256];
        uint* tokens = stackalloc uint[16];
        nint hEnum = 0;
        uint fetched;
        try
        {
            while (enumProperties(pImport, &hEnum, typeToken, tokens, 16, &fetched) >= 0 && fetched > 0)
                for (int i = 0; i < fetched; i++)
                {
                    uint declaring, chars = 0, attributes, signatureLength, constantType, constantChars, setter, getter, others;
                    nint signature, constant;
                    if (getPropertyProps(pImport, tokens[i], &declaring, name, 256, &chars, &attributes, &signature, &signatureLength, &constantType, &constant, &constantChars, &setter, &getter, null, 0, &others) >= 0
                        && chars > 1 && chars <= 256 && new ReadOnlySpan<char>(name, (int)chars - 1).SequenceEqual(property)) return tokens[i];
                }
        }
        finally { ((delegate* unmanaged[Cdecl]<nint, nint, void>)Slot(pImport, CloseEnum))(pImport, hEnum); }
        return 0;
    }

    // A field that the compiler made for something the program has a name for goes by that name: an auto-property's, an anonymous type's
    // property's, and a primary constructor's parameter's.
    private static string PropertyOrFieldName(string field)
        => CompilerName.Parse(field) is { Kind: CompilerName.AutoProperty or CompilerName.AnonymousProperty or CompilerName.PrimaryParameter, Of: { Length: > 0 } property } ? property : field;

    /// <summary>The name of an enum's <paramref name="number"/>, as the enum's own <c>ToString</c> writes it: the member of that number, or
    /// for a <c>[Flags]</c> enum the members that make it up. Null when there is none. <paramref name="pValue"/> is the enum's value, and
    /// <paramref name="ofItsType"/> are all the members of its type.</summary>
    public static string? EnumMemberName(nint pValue, object number, out IReadOnlyList<(string Name, object Number)> ofItsType)
    {
        ofItsType = [];
        nint value2 = QueryInterface(pValue, IID_ICorDebugValue2);
        if (value2 == 0) return null;
        nint type = 0, klass = 0, module = 0, pImport = 0;
        try
        {
            uint typeToken;
            if ((type = Out(value2, Value2GetExactType)) == 0 || (klass = Out(type, TypeGetClass)) == 0 || (module = Out(klass, ClassGetModule)) == 0
                || ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(klass, ClassGetToken))(klass, &typeToken) < 0
                || (pImport = GetMetaDataImport(module)) == 0) return null;

            ulong bits = number switch
            {
                sbyte n => (byte)n, byte n => n, short n => (ushort)n, ushort n => n, int n => (uint)n, uint n => n, long n => (ulong)n, ulong n => n,
                char n => n, bool n => n ? 1UL : 0, _ => 0,
            };
            List<(string Name, ulong Bits)> members = EnumMembers(pImport, typeToken);
            ofItsType = members.ConvertAll(m => (m.Name, number switch
            {
                sbyte => (sbyte)m.Bits, byte => (byte)m.Bits, short => (short)m.Bits, ushort => (ushort)m.Bits, int => (int)m.Bits, uint => (uint)m.Bits,
                long => (long)m.Bits, char => (char)m.Bits, bool => m.Bits != 0, _ => (object)m.Bits,
            }));
            foreach ((string name, ulong own) in members)
                if (own == bits) return name;

            if (Attribute(pImport, typeToken, "System.FlagsAttribute").Length == 0) return null;
            var parts = new List<string>();
            foreach ((string name, ulong own) in members.OrderByDescending(m => m.Bits))
                if (own != 0 && (bits & own) == own) { parts.Insert(0, name); bits &= ~own; }
            return bits == 0 && parts.Count > 0 ? string.Join(", ", parts) : null;
        }
        finally
        {
            RuntimeNavigation.Release(value2);
            foreach (nint pUnk in new[] { type, klass, module, pImport })
                if (pUnk != 0) RuntimeNavigation.Release(pUnk);
        }
    }

    private static List<(string Name, ulong Bits)> EnumMembers(nint pImport, uint typeToken)
    {
        var getFieldProps = (delegate* unmanaged[Cdecl]<nint, uint, uint*, char*, uint, uint*, uint*, nint*, uint*, uint*, nint*, uint*, int>)Slot(pImport, GetFieldProps);
        var members = new List<(string, ulong)>();
        char* nameBuf = stackalloc char[256];
        foreach (uint token in FieldTokens(pImport, typeToken))
        {
            uint declClass = 0, pchName = 0, attr = 0, cbSig = 0, constantType = 0, pcchValue = 0;
            nint sig = 0, constant = 0;
            if (getFieldProps(pImport, token, &declClass, nameBuf, 256, &pchName, &attr, &sig, &cbSig, &constantType, &constant, &pcchValue) < 0
                || (attr & FdLiteral) == 0 || constant == 0 || pchName < 2) continue;
            // The constant lies in the metadata unaligned, in as many bytes as its type has.
            int size = constantType switch { 0x02 or 0x04 or 0x05 => 1, 0x03 or 0x06 or 0x07 => 2, 0x08 or 0x09 => 4, 0x0A or 0x0B => 8, _ => 0 };
            ulong bits = 0;
            for (int b = size - 1; b >= 0; b--) bits = bits << 8 | ((byte*)constant)[b];
            if (size > 0) members.Add((new string(nameBuf, 0, (int)pchName - 1), bits));
        }
        return members;
    }

    private static nint GetMetaDataImport(nint pModule)
    {
        var getMetaData = (delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pModule, ModuleGetMetaDataInterface);
        Guid iid = IID_IMetaDataImport;
        nint pImport;
        return getMetaData(pModule, &iid, &pImport) < 0 ? 0 : pImport;
    }
}
