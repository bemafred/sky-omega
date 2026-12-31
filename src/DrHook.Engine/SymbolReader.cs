// Read a module's Portable PDB for source mapping — IL-offset → (file, line) and local-slot →
// name. PURE MANAGED: System.Reflection.Metadata over the module FILE on disk (no ICorDebug, no
// native interop, no third-party package — System.Reflection.Metadata ships in the .NET ref pack,
// so this keeps DrHook.Engine BCL-only). Because it reads files, not a live process, it is
// deterministically unit-testable against any assembly's own PDB.
//
// This is the symbol layer that turns "Worker.Tick, IL offset 7" into "Worker.cs:42" and unnamed
// local slots into names — load-bearing for source-line breakpoints, named locals, and the
// client-side condition evaluation that conditional breakpoints need (the netcoredbg gap).

using System.Reflection.Metadata;
using System.Reflection.Metadata.Ecma335;
using System.Reflection.PortableExecutable;

namespace SkyOmega.DrHook.Engine;

/// <summary>A source line + file for an IL location.</summary>
public readonly record struct SourceLocation(string File, int Line);

/// <summary>A local variable's PDB slot index and name.</summary>
public readonly record struct LocalName(int Slot, string Name);

/// <summary>Reads a module's Portable PDB (embedded in the PE or a sidecar <c>.pdb</c>) for
/// IL↔source mapping. Dispose releases the underlying file streams.</summary>
public sealed class SymbolReader : IDisposable
{
    private readonly MetadataReaderProvider _provider;
    private readonly MetadataReader _pdb;
    private readonly PEReader? _pe; // held open when the PDB is embedded in the PE

    private SymbolReader(MetadataReaderProvider provider, MetadataReader pdb, PEReader? pe)
    {
        _provider = provider;
        _pdb = pdb;
        _pe = pe;
    }

    /// <summary>Open the Portable PDB of the build <paramref name="modulePath"/> is: embedded in the PE, else the sidecar
    /// <c>&lt;module&gt;.pdb</c> next to it, else the file at the path the PE names. Null when none is found.
    ///
    /// <para>A file is taken only when its id is the one the PE names. <c>dotnet run x.cs</c> after an edit renews the module
    /// and leaves the build before's .pdb beside it; the right one is where the compiler wrote it, at the path the PE names.
    /// Until 2026-12-24 the file beside the module was taken as it was, so a breakpoint stood where the line had been, and
    /// the target ran past it (finding 151). When the only file found is another build's, its path is in
    /// <paramref name="ofAnotherBuild"/>.</para></summary>
    public static SymbolReader? TryOpen(string modulePath, out string? ofAnotherBuild)
    {
        ofAnotherBuild = null;
        if (string.IsNullOrEmpty(modulePath) || !File.Exists(modulePath)) return null;
        try
        {
            return OpenFrom(new PEReader(File.OpenRead(modulePath)), Path.ChangeExtension(modulePath, ".pdb"), out ofAnotherBuild);
        }
        catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <inheritdoc cref="TryOpen(string, out string?)"/>
    public static SymbolReader? TryOpen(string modulePath) => TryOpen(modulePath, out _);

    /// <summary>As <see cref="TryOpen(string, out string?)"/>, for a bundled single-file module: its assembly has no PE on
    /// disk, so the PE is <paramref name="loadedImage"/>, read from the target's memory by <see cref="Interop.ModuleImage"/>.
    /// <paramref name="sidecar"/> is the .pdb next to the apphost (the <c>DebugType=portable</c> shape), if there can be one.
    /// Null when the image cannot be read as a PE either.</summary>
    public static SymbolReader? TryOpenFromImage(byte[]? loadedImage, string? sidecar, out string? ofAnotherBuild)
    {
        ofAnotherBuild = null;
        if (loadedImage is null || loadedImage.Length == 0) return null;
        // A single-file bundled assembly is held in FILE layout (flat, as stored in the bundle), so
        // parse that first; fall back to the section-mapped IsLoadedImage layout for a normally-mapped
        // image. PrefetchEntireImage copies the bytes so the backing MemoryStream needn't outlive this.
        foreach (PEStreamOptions options in new[] { PEStreamOptions.PrefetchEntireImage, PEStreamOptions.IsLoadedImage | PEStreamOptions.PrefetchEntireImage })
        {
            try
            {
                if (OpenFrom(new PEReader(new MemoryStream(loadedImage), options), sidecar, out ofAnotherBuild) is { } symbols) return symbols;
                if (ofAnotherBuild is not null) return null; // this layout was read, and the file is not this build's
            }
            catch (Exception ex) when (ex is BadImageFormatException or IOException or InvalidOperationException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <summary>The PDB <paramref name="pe"/> names: embedded in it, or a file with the id it names. Keeps
    /// <paramref name="pe"/> open for an embedded one, and disposes it otherwise.</summary>
    private static SymbolReader? OpenFrom(PEReader pe, string? sidecar, out string? ofAnotherBuild)
    {
        ofAnotherBuild = null;
        bool kept = false;
        try
        {
            BlobContentId? named = null;
            string? writtenAt = null;
            foreach (DebugDirectoryEntry entry in pe.ReadDebugDirectory())
            {
                if (entry.Type == DebugDirectoryEntryType.EmbeddedPortablePdb)
                {
                    MetadataReaderProvider embedded = pe.ReadEmbeddedPortablePdbDebugDirectoryData(entry);
                    var symbols = new SymbolReader(embedded, embedded.GetMetadataReader(), pe);
                    kept = true;
                    return symbols;
                }
                if (entry.Type != DebugDirectoryEntryType.CodeView || !entry.IsPortableCodeView) continue;
                CodeViewDebugDirectoryData codeView = pe.ReadCodeViewDebugDirectoryData(entry);
                named = new BlobContentId(codeView.Guid, entry.Stamp);
                // Only a plain local path: a build machine's share is not asked for.
                if (Path.IsPathFullyQualified(codeView.Path) && !codeView.Path.StartsWith(@"\\", StringComparison.Ordinal)) writtenAt = codeView.Path;
            }

            foreach (string? file in (string?[])[sidecar, writtenAt])
            {
                if (file is null || !File.Exists(file)) continue;
                MetadataReaderProvider? provider = null;
                try
                {
                    provider = MetadataReaderProvider.FromPortablePdbStream(File.OpenRead(file));
                    MetadataReader pdb = provider.GetMetadataReader();
                    if (named is { } id && pdb.DebugMetadataHeader is { } header && new BlobContentId(header.Id) == id)
                    {
                        ofAnotherBuild = null;
                        return new SymbolReader(provider, pdb, null);
                    }
                    ofAnotherBuild ??= file;
                }
                // Not a Portable PDB, or not to be read: the next file may be.
                catch (Exception ex) when (ex is BadImageFormatException or IOException or UnauthorizedAccessException) { }
                provider?.Dispose();
            }
            return null;
        }
        finally { if (!kept) pe.Dispose(); }
    }

    /// <summary>Map an <c>mdMethodDef</c> token + IL offset to its source file and line (the line
    /// of the nearest sequence point at or before the offset). Null if unmapped.</summary>
    public SourceLocation? TryGetLine(int methodToken, int ilOffset)
    {
        if ((methodToken >> 24) != 0x06) return null; // not an mdMethodDef
        try
        {
            MethodDebugInformationHandle handle =
                MetadataTokens.MethodDefinitionHandle(methodToken & 0x00FFFFFF).ToDebugInformationHandle();
            MethodDebugInformation info = _pdb.GetMethodDebugInformation(handle);

            SourceLocation? best = null;
            int bestOffset = -1;
            foreach (SequencePoint sp in info.GetSequencePoints())
            {
                if (sp.IsHidden || sp.Offset > ilOffset || sp.Offset <= bestOffset) continue;
                bestOffset = sp.Offset;
                best = new SourceLocation(_pdb.GetString(_pdb.GetDocument(sp.Document).Name), sp.StartLine);
            }
            return best;
        }
        catch (BadImageFormatException)
        {
            return null;
        }
    }

    /// <summary>The IL offset of every statement with a line in the method <paramref name="methodToken"/>, in increasing order.
    /// Empty when it has no sequence points.</summary>
    public IReadOnlyList<int> Statements(int methodToken)
    {
        if ((methodToken >> 24) != 0x06) return []; // not an mdMethodDef
        try
        {
            MethodDebugInformation info = _pdb.GetMethodDebugInformation(
                MetadataTokens.MethodDefinitionHandle(methodToken & 0x00FFFFFF).ToDebugInformationHandle());
            return info.SequencePointsBlob.IsNil ? [] : info.GetSequencePoints().Where(sp => !sp.IsHidden).Select(sp => sp.Offset).Distinct().ToList();
        }
        catch (BadImageFormatException)
        {
            return [];
        }
    }

    private List<(int Token, IReadOnlyList<int> Offsets)>? _waysIn;

    /// <summary>Where a thread comes into each method that has a statement with a line: at its first statement. An iterator's or an
    /// <c>async</c> method's body, the <c>MoveNext</c> the compiler made, is entered again where it left off, so every statement of it
    /// is a way in. Read once.</summary>
    public IReadOnlyList<(int Token, IReadOnlyList<int> Offsets)> WaysIn()
    {
        if (_waysIn is not null) return _waysIn;
        var waysIn = new List<(int, IReadOnlyList<int>)>();
        foreach (MethodDebugInformationHandle handle in _pdb.MethodDebugInformation)
        {
            try
            {
                MethodDebugInformation info = _pdb.GetMethodDebugInformation(handle);
                if (info.SequencePointsBlob.IsNil) continue;
                IEnumerable<int> statements = info.GetSequencePoints().Where(sp => !sp.IsHidden).Select(sp => sp.Offset);
                List<int> offsets = info.GetStateMachineKickoffMethod().IsNil ? statements.Take(1).ToList() : statements.Distinct().ToList();
                if (offsets.Count > 0) waysIn.Add((0x06000000 | MetadataTokens.GetRowNumber(handle), offsets));
            }
            catch (BadImageFormatException) { } // this method's are not to be read: the others' are
        }
        return _waysIn = waysIn;
    }

    /// <summary>The IL ranges <c>[start, end)</c> a step over or into runs through, in the method
    /// <paramref name="methodToken"/> from <paramref name="ilOffset"/>: the statement that holds the offset, and every
    /// hidden sequence point's code (compiler code with no line of its own, such as a loop's branch back). Each range
    /// runs from its sequence point to the next one, or to <paramref name="ilSize"/> after the last. So the step ends on
    /// the first statement with a line it reaches, or in the caller. Empty when the method has no sequence points, or
    /// none at or before the offset.</summary>
    public IReadOnlyList<(int Start, int End)> StepRanges(int methodToken, int ilOffset, int ilSize)
    {
        if ((methodToken >> 24) != 0x06) return []; // not an mdMethodDef
        try
        {
            MethodDebugInformationHandle handle =
                MetadataTokens.MethodDefinitionHandle(methodToken & 0x00FFFFFF).ToDebugInformationHandle();
            MethodDebugInformation info = _pdb.GetMethodDebugInformation(handle);
            if (info.SequencePointsBlob.IsNil) return [];

            // A Portable PDB lists a method's sequence points in increasing IL offset.
            List<SequencePoint> points = info.GetSequencePoints().ToList();
            int statement = points.FindLastIndex(sp => sp.Offset <= ilOffset);
            if (statement < 0) return [];
            List<(int Start, int End)> ranges = new();
            for (int i = 0; i < points.Count; i++)
            {
                if (i != statement && !points[i].IsHidden) continue;
                int end = points.Skip(i + 1).Select(sp => sp.Offset).FirstOrDefault(o => o > points[i].Offset, ilSize);
                if (end > points[i].Offset) ranges.Add((points[i].Offset, end));
            }
            return ranges;
        }
        catch (BadImageFormatException)
        {
            return [];
        }
    }

    /// <summary>Reverse of <see cref="TryGetLine"/>: find the method + IL offset for a source
    /// <paramref name="line"/> in a document that <paramref name="fileHint"/> names (<see cref="Names"/>). Binds
    /// to the nearest sequence point at or after the line (debugger convention): <paramref name="boundLine"/> is its
    /// line, the one a hit stops on. False if none.</summary>
    public bool TryFindLine(string fileHint, int line, out int methodToken, out int ilOffset, out int boundLine)
    {
        methodToken = 0;
        ilOffset = 0;
        boundLine = 0;
        int bestLine = int.MaxValue;
        foreach (MethodDebugInformationHandle handle in _pdb.MethodDebugInformation)
        {
            MethodDebugInformation info;
            try { info = _pdb.GetMethodDebugInformation(handle); }
            catch (BadImageFormatException) { continue; }
            if (info.SequencePointsBlob.IsNil) continue;

            foreach (SequencePoint sp in info.GetSequencePoints())
            {
                if (sp.IsHidden || sp.StartLine < line || sp.StartLine >= bestLine) continue;
                string doc = _pdb.GetString(_pdb.GetDocument(sp.Document).Name);
                if (!Names(doc, fileHint)) continue;
                bestLine = sp.StartLine;
                methodToken = MetadataTokens.GetToken(handle.ToDefinitionHandle());
                ilOffset = sp.Offset;
                boundLine = sp.StartLine;
            }
        }
        return methodToken != 0;
    }

    /// <summary>Whether <paramref name="written"/>, a file name or as much of its path as one cares to write, names the PDB's
    /// <paramref name="document"/>: the same path parts from the end, in either kind of slash and any case. Until 2026-12-23 it was
    /// looked for anywhere in the document's name, as written: <c>Buffer.cs</c> named <c>TextBuffer.cs</c> too, and on Windows a path
    /// written with forward slashes named nothing.</summary>
    internal static bool Names(string document, string written)
    {
        string whole = document.Replace('\\', '/'), end = written.Replace('\\', '/');
        while (end.StartsWith("./", StringComparison.Ordinal)) end = end[2..];
        return end.Length > 0 && whole.EndsWith(end, StringComparison.OrdinalIgnoreCase)
            && (whole.Length == end.Length || end[0] == '/' || whole[whole.Length - end.Length - 1] == '/');
    }

    /// <summary>Whether this PDB has a document that <paramref name="fileHint"/> names (<see cref="Names"/>): the module was built
    /// from that file. Where <see cref="TryFindLine"/> then finds no line, the file has no code at or after it.</summary>
    public bool HasDocument(string fileHint)
    {
        foreach (DocumentHandle handle in _pdb.Documents)
        {
            try
            {
                if (Names(_pdb.GetString(_pdb.GetDocument(handle).Name), fileHint))
                    return true;
            }
            catch (BadImageFormatException) { }
        }
        return false;
    }

    /// <summary>Local variable names (slot → name) of an <c>mdMethodDef</c> token that are in scope at <paramref name="ilOffset"/>, or
    /// all of the method's when it is -1. Two blocks can each have a local of one name, and optimized code can keep two blocks' locals in one
    /// slot: only the scope tells which is meant (finding 161). In a <paramref name="caller"/>'s frame the offset can be the one after the
    /// call, which a block may end at. Empty if the method has no PDB local scopes.</summary>
    public IReadOnlyList<LocalName> GetLocalNames(int methodToken, int ilOffset = -1, bool caller = false)
    {
        List<LocalName> names = new();
        if ((methodToken >> 24) != 0x06) return names;
        try
        {
            MethodDefinitionHandle method = MetadataTokens.MethodDefinitionHandle(methodToken & 0x00FFFFFF);
            foreach (LocalScopeHandle scopeHandle in _pdb.GetLocalScopes(method))
            {
                LocalScope scope = _pdb.GetLocalScope(scopeHandle);
                if (ilOffset >= 0 && !(scope.StartOffset <= ilOffset && ilOffset < scope.EndOffset) && !(caller && scope.StartOffset < ilOffset && ilOffset == scope.EndOffset)) continue;
                foreach (LocalVariableHandle lvHandle in scope.GetLocalVariables())
                {
                    LocalVariable lv = _pdb.GetLocalVariable(lvHandle);
                    if ((lv.Attributes & LocalVariableAttributes.DebuggerHidden) != 0) continue;
                    names.Add(new LocalName(lv.Index, _pdb.GetString(lv.Name)));
                }
            }
        }
        catch (BadImageFormatException)
        {
            // malformed PDB scope — return what we have
        }
        return names;
    }

    // "State Machine Hoisted Local Scopes" of the Portable PDB format: https://github.com/dotnet/runtime/blob/main/docs/design/specs/PortablePdb-Metadata.md
    private static readonly Guid HoistedLocalScopes = new("6DA9A61E-F8C7-4874-BE62-68BC5630DF71");

    /// <summary>Which locals of an async method or an iterator are in scope at <paramref name="ilOffset"/> of the method that runs it,
    /// <paramref name="methodToken"/>. The compiler keeps them in fields, numbered from 1 (<see cref="CompilerName.Number"/>), and writes their scopes apart
    /// from the other locals'. By number less one: true in scope, false not, null when the PDB has no scope for it. Empty when it has none at
    /// all. <paramref name="caller"/> as in <see cref="GetLocalNames"/>.</summary>
    internal IReadOnlyList<bool?> HoistedLocalsInScope(int methodToken, int ilOffset, bool caller = false)
    {
        List<bool?> inScope = new();
        if ((methodToken >> 24) != 0x06 || ilOffset < 0) return inScope;
        try
        {
            foreach (CustomDebugInformationHandle handle in _pdb.GetCustomDebugInformation(MetadataTokens.MethodDefinitionHandle(methodToken & 0x00FFFFFF)))
            {
                CustomDebugInformation information = _pdb.GetCustomDebugInformation(handle);
                if (_pdb.GetGuid(information.Kind) != HoistedLocalScopes) continue;
                BlobReader scopes = _pdb.GetBlobReader(information.Value);
                while (scopes.RemainingBytes >= 2 * sizeof(uint))
                {
                    long start = scopes.ReadUInt32(), end = start + scopes.ReadUInt32();
                    inScope.Add(end == start ? null : (start <= ilOffset && ilOffset < end) || (caller && start < ilOffset && ilOffset == end));
                }
            }
        }
        catch (BadImageFormatException)
        {
            // malformed debug information: what was read until there
        }
        return inScope;
    }

    /// <summary>Whether the code at <paramref name="ilOffset"/> in the method <paramref name="methodToken"/> is the compiler's own, with
    /// no line: its sequence point is a hidden one. Such code is at the start of a method that reads a parameter in a lambda (the object
    /// that holds the parameter is made there), and at a loop's branch back.</summary>
    internal bool IsCompilersCode(int methodToken, int ilOffset)
    {
        if ((methodToken >> 24) != 0x06) return false; // not an mdMethodDef
        try
        {
            MethodDebugInformation info = _pdb.GetMethodDebugInformation(MetadataTokens.MethodDefinitionHandle(methodToken & 0x00FFFFFF).ToDebugInformationHandle());
            // A Portable PDB lists a method's sequence points in increasing IL offset. With none at or before the offset this is the default, which is not hidden.
            return !info.SequencePointsBlob.IsNil && info.GetSequencePoints().LastOrDefault(sp => sp.Offset <= ilOffset).IsHidden;
        }
        catch (BadImageFormatException) { return false; }
    }

    public void Dispose()
    {
        _provider.Dispose();
        _pe?.Dispose();
    }
}
