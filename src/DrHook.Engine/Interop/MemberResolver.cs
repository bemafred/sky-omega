// Resolve a member (property getter) on the RUNTIME TYPE of a value, walking inheritance
// across MODULES — so an expression like `box.Size` resolves `get_Size` on box's actual class,
// and `ex.Message` resolves `get_Message` on System.Exception in CoreLib even though the runtime
// type lives in the user's module.
//
// Chain: value → ICorDebugValue2.GetExactType@3 → ICorDebugType; then a loop:
//   GetClass@4 → ICorDebugClass → GetModule@3 / GetToken@4 → (module, mdTypeDef);
//   the type's own method of the name that takes no arguments → if found, get an ICorDebugFunction and,
//     for a generic type, its type arguments, without which the runtime refuses the call (finding 163);
//   else ICorDebugType.GetBase@7 → next Type (may live in a DIFFERENT module, handled by the
//     runtime — no manual mdTypeRef resolution needed); loop.
//
// Slots + IIDs verified from cordebug.idl (probes 36, 37). This GetExactType-based approach
// supersedes the previous Reference→Dereference→ObjectValue chain (which couldn't reach strings
// or arrays and didn't cross module boundaries). Probes 24/25/27/30/35 still pass through this
// path — GetExactType returns the same Class for plain-object cases.
//
// PRECONDITION: process synchronized (called at a stop).

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class MemberResolver
{
    private static readonly Guid IID_ICorDebugValue2 = new("5E0B54E7-D88A-4626-9420-A691E0A78B49");
    private static readonly Guid IID_IMetaDataImport = new("7DAC8207-D3AE-4C75-9B67-92801A497D44");

    private const int Value2GetExactType = 3;   // ICorDebugValue2
    private const int TypeGetClass       = 4;   // ICorDebugType
    private const int TypeGetBase        = 7;
    private const int ClassGetModule     = 3;   // ICorDebugClass
    private const int ClassGetToken      = 4;
    private const int TypeEnumerateTypeParameters = 5;
    private const int TypeEnumNext       = 7;   // ICorDebugTypeEnum (ICorDebugEnum + Next)
    private const int ModuleGetMetaDataInterface = 14; // ICorDebugModule
    // IMetaDataImport (cor.h vtable order)
    private const int CloseEnum = 3;
    private const int EnumMethodsWithName = 19;
    private const int GetMethodProps = 30;
    private const uint MdStatic = 0x0010, MdVirtual = 0x0040, MdNewSlot = 0x0100; // CorMethodAttr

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

    /// <summary>One type of a value's chain, its own the first (Depth 0) and then its bases. Its pointers live while it is answered for.</summary>
    internal readonly record struct Level(nint Type, nint Module, nint Import, uint Token, int Depth);

    /// <summary>A method to call on a value: its <c>ICorDebugFunction</c> and its type's arguments, all OWNED.</summary>
    internal readonly record struct Method(nint Function, nint[] TypeArguments, bool IsStatic)
    {
        public void Release()
        {
            RuntimeNavigation.Release(Function);
            foreach (nint argument in TypeArguments) RuntimeNavigation.Release(argument);
        }
    }

    /// <summary>Resolve the property getter <c>get_<paramref name="memberName"/></c> on the runtime
    /// type of <paramref name="pThisValue"/> (walking inherited members across modules), as an owned
    /// <c>ICorDebugFunction</c> (caller releases). Returns 0 if the value has no exact type or no
    /// ancestor declares the member. Of a generic type the function alone cannot be called: <see cref="Find"/>.</summary>
    public static nint ResolveGetter(nint pThisValue, string memberName)
    {
        if (Find(pThisValue, "get_" + memberName) is not { } getter) return 0;
        foreach (nint argument in getter.TypeArguments) RuntimeNavigation.Release(argument);
        return getter.Function;
    }

    /// <summary>The method <paramref name="name"/> without parameters as C# finds it from the type <paramref name="from"/> bases away, or
    /// null. In a type nearer than that one only an override is that method; another of the name hides it from others, not from there.</summary>
    public static Method? Find(nint pValue, string name, int from = 0) => Up<Method?>(pValue, level =>
    {
        (uint method, bool isStatic, bool isOverride) = MethodNamed(level, name);
        if (method == 0 || level.Depth < from && !isOverride) return null;
        nint function = Eval.GetFunction(level.Module, method);
        return function == 0 ? null : new Method(function, TypeArguments(level.Type), isStatic);
    });

    /// <summary>The type's own method of the name that takes no arguments and is not generic itself; token 0 when it has none.</summary>
    internal static (uint Token, bool IsStatic, bool IsOverride) MethodNamed(Level level, string name)
    {
        var getMethodProps = (delegate* unmanaged[Cdecl]<nint, uint, uint*, char*, uint, uint*, uint*, nint*, uint*, uint*, uint*, int>)Slot(level.Import, GetMethodProps);
        nint found = 0;
        uint* methods = stackalloc uint[16];
        uint fetched = 0;
        fixed (char* pName = name)
            if (((delegate* unmanaged[Cdecl]<nint, nint*, uint, char*, uint*, uint, uint*, int>)Slot(level.Import, EnumMethodsWithName))(level.Import, &found, level.Token, pName, methods, 16, &fetched) < 0) fetched = 0;
        ((delegate* unmanaged[Cdecl]<nint, nint, void>)Slot(level.Import, CloseEnum))(level.Import, found);
        for (int i = 0; i < fetched; i++)
        {
            uint declaring, chars, attributes, signatureLength, address, implementation;
            nint signature;
            if (getMethodProps(level.Import, methods[i], &declaring, null, 0, &chars, &attributes, &signature, &signatureLength, &address, &implementation) < 0 || signatureLength < 2) continue;
            // The signature begins with how it is called and the number of its parameters.
            if ((((byte*)signature)[0] & 0x10 /* GENERIC */) != 0 || ((byte*)signature)[1] != 0) continue;
            return (methods[i], (attributes & MdStatic) != 0, (attributes & (MdVirtual | MdNewSlot)) == MdVirtual);
        }
        return default;
    }

    private static nint[] TypeArguments(nint type)
    {
        nint arguments = Out(type, TypeEnumerateTypeParameters);
        if (arguments == 0) return [];
        var owned = new List<nint>();
        try
        {
            nint argument;
            uint fetched;
            while (((delegate* unmanaged[Cdecl]<nint, uint, nint*, uint*, int>)Slot(arguments, TypeEnumNext))(arguments, 1, &argument, &fetched) >= 0 && fetched == 1) owned.Add(argument);
        }
        finally { RuntimeNavigation.Release(arguments); }
        return owned.ToArray();
    }

    /// <summary>From the value's type up through its bases, until one is answered for.</summary>
    internal static T? Up<T>(nint pValue, Func<Level, T?> answer)
    {
        nint value2 = pValue == 0 ? 0 : QueryInterface(pValue, IID_ICorDebugValue2);
        if (value2 == 0) return default;
        nint type = Out(value2, Value2GetExactType);
        RuntimeNavigation.Release(value2);
        for (int depth = 0; type != 0; depth++)
        {
            nint klass = Out(type, TypeGetClass), module = klass == 0 ? 0 : Out(klass, ClassGetModule), import = 0;
            Guid iid = IID_IMetaDataImport;
            uint token = 0;
            T? answered = default;
            try
            {
                if (module != 0 && ((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(klass, ClassGetToken))(klass, &token) >= 0
                    && ((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(module, ModuleGetMetaDataInterface))(module, &iid, &import) >= 0)
                    answered = answer(new Level(type, module, import, token, depth));
            }
            finally { foreach (nint pUnk in new[] { import, module, klass }) if (pUnk != 0) RuntimeNavigation.Release(pUnk); }
            nint baseType = answered is null ? Out(type, TypeGetBase) : 0;
            RuntimeNavigation.Release(type);
            type = baseType;
            if (answered is not null) return answered;
        }
        return default;
    }
}
