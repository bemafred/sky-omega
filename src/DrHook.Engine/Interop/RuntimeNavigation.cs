// CONSUME-direction navigation of the live object graph: walk an attached process down to its
// modules. Done with RAW V-table calls (slot numbers only — no QueryInterface, no GUIDs), so
// this depends solely on the documented cordebug.idl slot layout (finding 03), not on
// interface IIDs we'd otherwise have to transcribe and risk getting wrong. The slots are
// validated empirically by probe 10.
//
// PRECONDITION: the debuggee must be SYNCHRONIZED (stopped) — ICorDebug inspection requires it.
// Callers reach here only at a stop (after WaitForStop). Every pointer returned by an
// enumerator's Next is an owned (AddRef'd) reference and is Released here.

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class RuntimeNavigation
{
    // V-table slots (3 IUnknown + interface methods in IDL order; finding 03 / cordebug.idl).
    private const int ProcessEnumerateAppDomains = 26;   // ICorDebugProcess  (Controller 3-12, own 13-)
    private const int AppDomainEnumerateAssemblies = 14; // ICorDebugAppDomain (Controller 3-12, own 13-)
    private const int AssemblyEnumerateModules = 5;      // ICorDebugAssembly  (IUnknown 0-2, own 3-)
    private const int ModuleGetName = 6;                 // ICorDebugModule    (IUnknown 0-2, own 3-)
    private const int EnumNext = 7;                       // ICorDebug*Enum : ICorDebugEnum (Skip3,Reset4,Clone5,GetCount6,Next7)

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    /// <summary>IUnknown::AddRef (slot 1): a reference of the caller's own, which it releases with <see cref="Release"/>.</summary>
    internal static uint AddRef(nint pUnk)
        => pUnk == 0 ? 0u : ((delegate* unmanaged[Cdecl]<nint, uint>)((nint*)*(nint*)pUnk)[1])(pUnk);

    /// <summary>The operating system's id of a thread (<c>ICorDebugThread::GetID</c>, slot 4), or 0 for no thread. Two
    /// stops on the same thread may come with different <c>ICorDebugThread</c> pointers, so a thread is compared by this.</summary>
    internal static int ThreadId(nint pThread)
    {
        if (pThread == 0) return 0;
        uint id;
        return ((delegate* unmanaged[Cdecl]<nint, uint*, int>)((nint*)*(nint*)pThread)[4])(pThread, &id) < 0 ? 0 : (int)id;
    }

    /// <summary>IUnknown::Release (slot 2). Shared by the consume-direction interop helpers
    /// that hold owned ICorDebug pointers.</summary>
    internal static uint Release(nint pUnk)
        => ((delegate* unmanaged[Cdecl]<nint, uint>)Slot(pUnk, 2))(pUnk);

    /// <summary>Names of all modules loaded in the (stopped) target, walking
    /// process → app domains → assemblies → modules.</summary>
    public static List<string> ModuleNames(nint pProcess)
    {
        List<string> names = new();
        foreach (nint appDomain in Drain(pProcess, ProcessEnumerateAppDomains))
        {
            foreach (nint assembly in Drain(appDomain, AppDomainEnumerateAssemblies))
            {
                foreach (nint module in Drain(assembly, AssemblyEnumerateModules))
                {
                    names.Add(ModuleName(module));
                    Release(module);
                }
                Release(assembly);
            }
            Release(appDomain);
        }
        return names;
    }

    /// <summary>The class with this <c>mdTypeDef</c> token (<c>ICorDebugModule::GetClassFromToken</c>), OWNED by the caller, or 0.</summary>
    public static nint ClassOf(nint pModule, uint type)
    {
        nint pClass;
        return type != 0 && ((delegate* unmanaged[Cdecl]<nint, uint, nint*, int>)((nint*)*(nint*)pModule)[11])(pModule, type, &pClass) >= 0 ? pClass : 0;
    }

    /// <summary>Whether .NET calls <c>CustomNotification</c> for an object of this class (<c>ICorDebugProcess3::SetEnableCustomNotification</c>). Returns the HRESULT.</summary>
    public static int EnableNotification(nint pProcess, nint pClass, bool enable)
    {
        Guid iid = new("2EE06488-C0D4-42B1-B26D-F3795EF606FB");
        nint process3 = 0;
        int hr = ((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)((nint*)*(nint*)pProcess)[0])(pProcess, &iid, &process3);
        if (hr < 0) return hr;
        hr = ((delegate* unmanaged[Cdecl]<nint, nint, int, int>)((nint*)*(nint*)process3)[3])(process3, pClass, enable ? 1 : 0);
        Release(process3);
        return hr;
    }

    /// <summary>The thread stands still when the target is continued (<c>ICorDebugThread::SetDebugState</c>, THREAD_SUSPEND). Returns the HRESULT.</summary>
    public static int StandStill(nint pThread) => ((delegate* unmanaged[Cdecl]<nint, int, int>)((nint*)*(nint*)pThread)[7])(pThread, 1);

    /// <summary>Every module loaded in the (stopped) target, each with its name, as OWNED references the caller must Release.</summary>
    public static List<(nint Module, string Name)> Modules(nint pProcess)
    {
        List<(nint, string)> modules = new();
        foreach (nint appDomain in Drain(pProcess, ProcessEnumerateAppDomains))
        {
            foreach (nint assembly in Drain(appDomain, AppDomainEnumerateAssemblies))
            {
                foreach (nint module in Drain(assembly, AssemblyEnumerateModules)) modules.Add((module, ModuleName(module)));
                Release(assembly);
            }
            Release(appDomain);
        }
        return modules;
    }

    /// <summary>The first loaded module whose name contains <paramref name="nameSubstring"/>
    /// (case-insensitive), as an OWNED reference the caller must Release via <see cref="Release"/>.
    /// Returns 0 if none match. All other enumerated pointers are released here.</summary>
    public static nint FindModule(nint pProcess, string nameSubstring)
    {
        // Prefer the MOST SPECIFIC match. A substring hint like "Mercury" is contained in
        // SkyOmega.Mercury.dll AND .Abstractions AND .Runtime; first-substring-wins picked one
        // arbitrarily (ADR-014 friction — the BindingTable breakpoint resolved against the wrong
        // assembly until the hint was made "Mercury.dll"). Among all containing modules, prefer an
        // exact assembly-name match, then the hint as the last namespace segment, then the shortest
        // (least-qualified) name. A unique-substring hint still resolves to its single match.
        nint best = 0;
        string bestName = "";
        foreach (nint appDomain in Drain(pProcess, ProcessEnumerateAppDomains))
        {
            foreach (nint assembly in Drain(appDomain, AppDomainEnumerateAssemblies))
            {
                foreach (nint module in Drain(assembly, AssemblyEnumerateModules))
                {
                    string name = ModuleName(module);
                    if (name.Contains(nameSubstring, StringComparison.OrdinalIgnoreCase)
                        && IsBetterModuleMatch(name, bestName, nameSubstring))
                    {
                        if (best != 0) Release(best);
                        best = module;          // keep — owned by the caller (released if later superseded)
                        bestName = name;
                    }
                    else
                    {
                        Release(module);
                    }
                }
                Release(assembly);
            }
            Release(appDomain);
        }
        return best;
    }

    // True if `candidate` is a more specific match for `hint` than the current `best` (empty = none yet).
    private static bool IsBetterModuleMatch(string candidate, string best, string hint)
    {
        if (best.Length == 0) return true;
        int c = ModuleMatchScore(candidate, hint), b = ModuleMatchScore(best, hint);
        return c != b ? c > b : candidate.Length < best.Length; // tie → the less-qualified (shorter) name
    }

    // 3 = exact assembly name (stem == hint); 2 = hint is the trailing namespace segment
    // (SkyOmega.Mercury for hint "Mercury"); 1 = mere substring. ".dll"/".exe" stripped from both.
    private static int ModuleMatchScore(string moduleName, string hint)
    {
        int slash = moduleName.LastIndexOfAny(['/', '\\']);
        string stem = StripExt(slash >= 0 ? moduleName[(slash + 1)..] : moduleName);
        string h = StripExt(hint);
        if (stem.Equals(h, StringComparison.OrdinalIgnoreCase)) return 3;
        if (stem.EndsWith("." + h, StringComparison.OrdinalIgnoreCase)) return 2;
        return 1;
    }

    private static string StripExt(string s)
        => s.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) || s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? s[..^4] : s;

    /// <summary>Resolve <paramref name="typeName"/>.<paramref name="methodName"/> in the module
    /// matching <paramref name="moduleNameSubstring"/> to an <c>mdMethodDef</c> token (0 if not
    /// found). Process must be synchronized.</summary>
    public static uint ResolveMethodToken(nint pProcess, string moduleNameSubstring, string typeName, string methodName)
    {
        nint pModule = FindModule(pProcess, moduleNameSubstring);
        if (pModule == 0) return 0;
        try { return MetadataResolver.ResolveMethodToken(pModule, typeName, methodName); }
        finally { Release(pModule); }
    }

    /// <summary>Call an <c>EnumerateX(out ICorDebug*Enum)</c> at <paramref name="enumerateSlot"/>,
    /// then drain it one element at a time. Returns owned references (caller releases each);
    /// the enumerator itself is released here. Not an iterator — function-pointer locals can't
    /// coexist with <c>yield</c>.</summary>
    private static List<nint> Drain(nint pParent, int enumerateSlot)
    {
        List<nint> items = new();

        nint pEnum;
        int hr = ((delegate* unmanaged[Cdecl]<nint, nint*, int>)Slot(pParent, enumerateSlot))(pParent, &pEnum);
        if (hr < 0 || pEnum == 0) return items;

        var next = (delegate* unmanaged[Cdecl]<nint, uint, nint*, uint*, int>)Slot(pEnum, EnumNext);
        while (true)
        {
            nint one;
            uint fetched;
            if (next(pEnum, 1, &one, &fetched) < 0 || fetched == 0) break;
            items.Add(one);
        }
        Release(pEnum);
        return items;
    }

    /// <summary>ICorDebugModule.GetName(ULONG32 cchName, ULONG32* pcchName, WCHAR szName[]).
    /// Two-call buffer pattern: size, then fill. <paramref name="pcchName"/> includes the NUL.</summary>
    internal static string ModuleName(nint pModule)
    {
        var getName = (delegate* unmanaged[Cdecl]<nint, uint, uint*, char*, int>)Slot(pModule, ModuleGetName);

        uint needed = 0;
        if (getName(pModule, 0, &needed, null) < 0 || needed == 0) return "";

        char[] buffer = new char[needed];
        fixed (char* p = buffer)
        {
            uint written = 0;
            if (getName(pModule, needed, &written, p) < 0) return "";
            int length = written > 0 ? (int)written - 1 : 0; // drop the trailing NUL
            return new string(buffer, 0, length);
        }
    }
}
