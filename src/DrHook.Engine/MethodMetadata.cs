// Read a method's ARGUMENT names from a module's PE metadata, and find methods by name in it — the assembly-metadata counterpart
// to SymbolReader's PDB local names. Parameter names and instance-vs-static (the HasThis bit) are
// NOT in the Portable PDB; they live in the main assembly metadata (the Param table + the method
// signature's calling convention). PURE MANAGED: System.Reflection.Metadata over the module FILE on
// disk (no ICorDebug, no native interop, no third-party package — ships in the .NET ref pack, so
// DrHook.Engine stays BCL-only). Because it reads a file, not a live process, it is deterministically
// unit-testable against any assembly's own metadata — the same testability bar as SymbolReader.

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace SkyOmega.DrHook.Engine;

/// <summary>Resolves a method's argument names from its module's PE metadata, so a stack frame's
/// arguments carry their real source names (<c>this</c> + declared parameters) instead of positional
/// placeholders. The argument-side counterpart to <see cref="SymbolReader.GetLocalNames"/>.</summary>
public static class MethodMetadata
{
    /// <summary>The ordered argument names of the method <paramref name="methodToken"/> (an
    /// <c>mdMethodDef</c>, high byte 0x06), aligned to <c>ICorDebugILFrame.GetArgument(i)</c> indices:
    /// index 0 is <c>this</c> for an instance method, then the declared parameters in signature order.
    /// An entry is empty (<c>""</c>) for a parameter with no name in metadata; the caller supplies a
    /// positional fallback. Empty list when <paramref name="modulePath"/> can't be read as a PE, it has
    /// no metadata, or the token is not a method.</summary>
    public static IReadOnlyList<string> ArgumentNames(string modulePath, int methodToken)
    {
        if (string.IsNullOrEmpty(modulePath) || !File.Exists(modulePath)) return Array.Empty<string>();
        if ((methodToken >> 24) != 0x06) return Array.Empty<string>(); // not an mdMethodDef
        try
        {
            using PEReader pe = new(File.OpenRead(modulePath));
            if (!pe.HasMetadata) return Array.Empty<string>();
            MetadataReader md = pe.GetMetadataReader();

            MethodDefinition method = md.GetMethodDefinition(
                MetadataTokens.MethodDefinitionHandle(methodToken & 0x00FFFFFF));

            var bySequence = new Dictionary<int, string>();
            foreach (ParameterHandle ph in method.GetParameters())
            {
                Parameter p = md.GetParameter(ph);
                bySequence[p.SequenceNumber] = p.Name.IsNil ? "" : md.GetString(p.Name);
            }
            return ArgumentNames(md.GetBlobReader(method.Signature), bySequence);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>The argument names of a method with this <paramref name="signature"/>, whose parameters have the names <paramref name="bySequence"/>, from 1; 0 is the
    /// return value. Whether there is a <c>this</c>, and how many parameters there are, only the signature says: a static method (every
    /// top-level program's local function, every static helper) has no receiver, and a parameter need not be in the Param table. The closure that a
    /// local function is given is not (finding 173).</summary>
    internal static IReadOnlyList<string> ArgumentNames(BlobReader signature, IReadOnlyDictionary<int, string> bySequence)
    {
        SignatureHeader header = signature.ReadSignatureHeader();
        if (header.IsGeneric) signature.ReadCompressedInteger(); // how many type parameters
        int parameters = signature.ReadCompressedInteger();
        List<string> ordered = new();
        if (header.IsInstance) ordered.Add("this");
        for (int sequence = 1; sequence <= parameters; sequence++) ordered.Add(bySequence.GetValueOrDefault(sequence, ""));
        return ordered;
    }

    /// <summary>A method found by name: its <c>mdMethodDef</c> token, and its type, name and parameters' names as one would write
    /// them, such as <c>Shop.Program.Parse(text)</c>.</summary>
    public readonly record struct FoundMethod(int Token, string Display);

    /// <summary>The methods in the module that <paramref name="functionName"/> names, every overload: <c>Method</c>,
    /// <c>Type.Method</c> or <c>Namespace.Type.Method</c>, matched from the end, and <c>Type.ctor</c> or <c>Type..ctor</c> for a
    /// constructor. A nested type is written with a dot, a generic one without its arity. A local function is found by its own name. Methods
    /// with no body, such as an interface's, are left out. Empty when the module cannot be read.</summary>
    public static IReadOnlyList<FoundMethod> FindMethods(string modulePath, string functionName)
    {
        if (string.IsNullOrEmpty(modulePath) || !File.Exists(modulePath)) return Array.Empty<FoundMethod>();
        try
        {
            using PEReader pe = new(File.OpenRead(modulePath));
            return FindMethods(pe, functionName);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            return Array.Empty<FoundMethod>();
        }
    }

    /// <summary>As <see cref="FindMethods(string, string)"/>, for a module with no file of its own: a single-file app's, from its
    /// image in the target's memory.</summary>
    public static IReadOnlyList<FoundMethod> FindMethods(byte[]? loadedImage, string functionName)
    {
        if (loadedImage is null || loadedImage.Length == 0) return Array.Empty<FoundMethod>();
        // Flat, as a bundle stores it, or mapped by section: see SymbolReader.TryOpenFromImage.
        foreach (PEStreamOptions layout in new[] { PEStreamOptions.Default, PEStreamOptions.IsLoadedImage })
        {
            try
            {
                using PEReader pe = new(new MemoryStream(loadedImage), layout);
                if (pe.HasMetadata) return FindMethods(pe, functionName);
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or InvalidOperationException) { /* the other layout */ }
        }
        return Array.Empty<FoundMethod>();
    }

    private static List<FoundMethod> FindMethods(PEReader pe, string functionName)
    {
        List<FoundMethod> found = new();
        if (!pe.HasMetadata) return found;
        MetadataReader md = pe.GetMetadataReader();

        bool constructor = functionName.EndsWith(".ctor", StringComparison.Ordinal);
        string method = constructor ? ".ctor" : functionName[(functionName.LastIndexOf('.') + 1)..];
        string type = (constructor ? functionName[..^".ctor".Length] : functionName[..^method.Length]).TrimEnd('.');
        string localFunction = $"g__{method}|";   // the compiler's name for one: <Main>$>g__Shout|0_0

        foreach (TypeDefinitionHandle th in md.TypeDefinitions)
        {
            string typeName = NameOf(md, th);
            if (type.Length > 0 && typeName != type && !typeName.EndsWith("." + type, StringComparison.Ordinal)) continue;
            foreach (MethodDefinitionHandle mh in md.GetTypeDefinition(th).GetMethods())
            {
                MethodDefinition candidate = md.GetMethodDefinition(mh);
                string name = md.GetString(candidate.Name);
                bool local = name.Contains(localFunction, StringComparison.Ordinal);
                if ((name != method && !local) || candidate.RelativeVirtualAddress == 0) continue;
                IEnumerable<string> parameters = candidate.GetParameters().Select(md.GetParameter)
                    .Where(q => q.SequenceNumber > 0).OrderBy(q => q.SequenceNumber).Select(q => md.GetString(q.Name));
                found.Add(new FoundMethod(MetadataTokens.GetToken(mh), $"{typeName}.{(local ? method : name)}({string.Join(", ", parameters)})"));
            }
        }
        return found;
    }

    private static string NameOf(MetadataReader md, TypeDefinitionHandle handle)
    {
        TypeDefinition type = md.GetTypeDefinition(handle);
        string name = md.GetString(type.Name);
        int arity = name.IndexOf('`');
        if (arity > 0) name = name[..arity];
        if (!type.GetDeclaringType().IsNil) return $"{NameOf(md, type.GetDeclaringType())}.{name}";
        return type.Namespace.IsNil ? name : $"{md.GetString(type.Namespace)}.{name}";
    }
}
