// SymbolReader is pure file-based PDB reading, so it is unit-testable WITHOUT a live debuggee:
// the test opens THIS test assembly's own Portable PDB and reads back the symbols of a fixture
// method whose locals and source it controls. Deterministic, CI-safe — the testability bar the
// DrHook.Engine substrate is held to (docs/limits/drhook-testability.md).

using System.Reflection;
using SkyOmega.DrHook.Engine;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

public sealed class SymbolReaderTests
{
    // Fixture with named locals and a multi-line body so the PDB has both local scopes and
    // sequence points to read back. Kept simple and used so Debug builds preserve the locals.
    private static long ComputeFixture(int seed)
    {
        int doubled = seed * 2;
        long widened = doubled + 1L;
        return widened;
    }

    private static int FixtureToken =>
        typeof(SymbolReaderTests)
            .GetMethod(nameof(ComputeFixture), BindingFlags.NonPublic | BindingFlags.Static)!
            .MetadataToken;

    // A loop: the branch back from its condition to its body is compiler code with no line, a hidden sequence point.
    private static int LoopFixture(int count)
    {
        int sum = 0;
        for (int i = 0; i < count; i++)
            sum += i;
        return sum;
    }

    // A method with a blank line in it, where no statement starts. Its marker is on the statement after the blank line.
    private static int GapFixture(int seed)
    {
        int first = seed + 1;

        return first * 2;   // AFTER_THE_GAP
    }

    [Fact]
    public void TryOpen_FindsThisAssemblysPortablePdb()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);
    }

    // `dotnet run x.cs` after an edit renews x.dll and leaves the build before's x.pdb beside it. The right file is where the
    // compiler wrote it, at the path the dll names (finding 151).
    [Fact]
    public void TryOpen_PassesOverAnotherBuildsPdb_AndTakesTheOneTheModuleNames()
    {
        string built = typeof(SymbolReaderTests).Assembly.Location;
        string directory = Directory.CreateTempSubdirectory("drhook-symbols-").FullName;
        try
        {
            string module = Path.Combine(directory, "module.dll");
            File.Copy(built, module);
            File.Copy(Path.ChangeExtension(typeof(SymbolReader).Assembly.Location, ".pdb"), Path.ChangeExtension(module, ".pdb"));

            using SymbolReader? symbols = SymbolReader.TryOpen(module, out string? ofAnotherBuild);

            Assert.NotNull(symbols);
            Assert.Null(ofAnotherBuild);
            Assert.Contains(symbols!.GetLocalNames(FixtureToken), l => l.Name == "doubled");
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void TryOpen_WithOnlyAnotherBuildsPdb_OpensNone_AndNamesTheFile()
    {
        string built = typeof(SymbolReaderTests).Assembly.Location;
        string directory = Directory.CreateTempSubdirectory("drhook-symbols-").FullName;
        try
        {
            // The path the module names is made one where no file is: its last letters are written over.
            byte[] bytes = File.ReadAllBytes(built);
            byte[] name = System.Text.Encoding.UTF8.GetBytes(Path.GetFileNameWithoutExtension(built) + ".pdb\0");
            int at = bytes.AsSpan().LastIndexOf(name);
            Assert.True(at > 0, "The module names no .pdb.");
            "gone"u8.CopyTo(bytes.AsSpan(at));
            string module = Path.Combine(directory, "module.dll");
            File.WriteAllBytes(module, bytes);
            string beside = Path.ChangeExtension(module, ".pdb");
            File.Copy(Path.ChangeExtension(typeof(SymbolReader).Assembly.Location, ".pdb"), beside);

            Assert.Null(SymbolReader.TryOpen(module, out string? ofAnotherBuild));
            Assert.Equal(beside, ofAnotherBuild);

            // The same module, as a single-file app's is read: from its image, with the file beside the apphost.
            Assert.Null(SymbolReader.TryOpenFromImage(bytes, beside, out ofAnotherBuild));
            Assert.Equal(beside, ofAnotherBuild);

            // Its own .pdb beside it is taken, whatever the path it names.
            File.Copy(Path.ChangeExtension(built, ".pdb"), beside, overwrite: true);
            using SymbolReader? symbols = SymbolReader.TryOpen(module, out ofAnotherBuild);
            Assert.NotNull(symbols);
            Assert.Null(ofAnotherBuild);
            using SymbolReader? fromImage = SymbolReader.TryOpenFromImage(bytes, beside, out _);
            Assert.NotNull(fromImage);
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    [Fact]
    public void GetLocalNames_ReadsNamedLocals()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);

        IReadOnlyList<LocalName> locals = sym!.GetLocalNames(FixtureToken);

        Assert.Contains(locals, l => l.Name == "doubled");
        Assert.Contains(locals, l => l.Name == "widened");
    }

    // The locals of an async method are fields of its state machine, all there at once, and each has a scope as other locals have.
    private static async Task<int> AsyncFixture(int seed)
    {
        int whole = seed;
        await Task.Yield();
        {
            int first = 1;
            await Task.Yield();
            whole += first;   // IN_THE_FIRST_BLOCK
        }
        {
            int second = 2;
            await Task.Yield();
            whole += second;   // IN_THE_SECOND_BLOCK
        }
        return whole;   // AFTER_THE_BLOCKS
    }

    [Theory]
    [InlineData("IN_THE_FIRST_", "first whole")]
    [InlineData("IN_THE_SECOND_", "second whole")]
    [InlineData("AFTER_THE_BLO", "whole")]
    public async Task HoistedLocalsInScope_AreThoseOfTheLine(string marker, string names)
    {
        Assert.Equal(10, await AsyncFixture(7));
        Type machine = typeof(SymbolReaderTests).GetMethod(nameof(AsyncFixture), BindingFlags.NonPublic | BindingFlags.Static)!.GetCustomAttribute<System.Runtime.CompilerServices.AsyncStateMachineAttribute>()!.StateMachineType;
        int moveNext = machine.GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Instance)!.MetadataToken;
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);
        string source = sym!.TryGetLine(FixtureToken, ilOffset: 0)!.Value.File;
        int line = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("// " + marker, StringComparison.Ordinal)) + 1;
        Assert.True(sym.TryFindLine("SymbolReaderTests.cs", line, out int method, out int ilOffset, out _));
        Assert.Equal(moveNext, method);

        IReadOnlyList<bool?> inScope = sym.HoistedLocalsInScope(moveNext, ilOffset);

        Assert.Equal(names, string.Join(" ", machine.GetFields(BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance)
            .Select(f => CompilerName.Parse(f.Name)).Where(n => n is { Kind: CompilerName.Local } local && inScope[local.Number - 1] == true).Select(n => n!.Value.Of).Order(StringComparer.Ordinal)));
        Assert.Empty(sym.HoistedLocalsInScope(FixtureToken, 0)); // a method that is not async has none
    }

    [Fact]
    public void TryGetLine_MapsMethodEntryToSource()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);

        SourceLocation? loc = sym!.TryGetLine(FixtureToken, ilOffset: 0);

        Assert.NotNull(loc);
        Assert.EndsWith("SymbolReaderTests.cs", loc!.Value.File);
        Assert.True(loc.Value.Line > 0, "entry should map to a positive source line");
    }

    // A step over or into runs through the IL ranges StepRanges gives: the current statement, and the method's hidden
    // code, so that it ends on a statement with a line. ComputeFixture has no hidden code: from its entry, the one range
    // is the entry's statement, starting at the entry.
    [Fact]
    public void StepRanges_InAMethodWithNoHiddenCode_AreTheStatementAlone()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);
        MethodInfo fixture = typeof(SymbolReaderTests).GetMethod(nameof(ComputeFixture), BindingFlags.NonPublic | BindingFlags.Static)!;
        int ilSize = fixture.GetMethodBody()!.GetILAsByteArray()!.Length;

        IReadOnlyList<(int Start, int End)> ranges = sym!.StepRanges(fixture.MetadataToken, ilOffset: 0, ilSize);

        (int start, int end) = Assert.Single(ranges);
        Assert.Equal(0, start);
        Assert.True(end > 0 && end < ilSize, $"The entry's statement ends before the method's last one: {start}..{end} of {ilSize}.");
    }

    // LoopFixture's loop has hidden code. From the entry, the step's ranges are the entry's statement and each hidden
    // sequence point's code, in IL order and apart from one another.
    [Fact]
    public void StepRanges_AddTheMethodsHiddenCode()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);
        MethodInfo fixture = typeof(SymbolReaderTests).GetMethod(nameof(LoopFixture), BindingFlags.NonPublic | BindingFlags.Static)!;
        int ilSize = fixture.GetMethodBody()!.GetILAsByteArray()!.Length;

        IReadOnlyList<(int Start, int End)> ranges = sym!.StepRanges(fixture.MetadataToken, ilOffset: 0, ilSize);

        Assert.True(ranges.Count > 1, $"The loop's hidden code is in the ranges too: {string.Join(", ", ranges)}.");
        Assert.Equal(0, ranges[0].Start);
        for (int i = 1; i < ranges.Count; i++)
            Assert.True(ranges[i].Start >= ranges[i - 1].End, $"The ranges are in IL order and apart: {string.Join(", ", ranges)}.");
        Assert.True(ranges[^1].End <= ilSize, $"No range runs past the method's IL: {string.Join(", ", ranges)} of {ilSize}.");
    }

    // The last statement has no sequence point after it: its range runs to the end of the method's IL, so a step from it
    // ends in the caller.
    [Fact]
    public void StepRanges_FromTheLastStatement_RunToTheEndOfTheMethod()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);
        MethodInfo fixture = typeof(SymbolReaderTests).GetMethod(nameof(ComputeFixture), BindingFlags.NonPublic | BindingFlags.Static)!;
        int ilSize = fixture.GetMethodBody()!.GetILAsByteArray()!.Length;

        IReadOnlyList<(int Start, int End)> ranges = sym!.StepRanges(fixture.MetadataToken, ilOffset: ilSize - 1, ilSize);

        (int start, int end) = Assert.Single(ranges);
        Assert.Equal(ilSize, end);
        Assert.True(start > 0 && start <= ilSize - 1, $"The last statement starts inside the method: {start}..{end} of {ilSize}.");
    }

    // DrHook audit 2026-12-15, item 9: a breakpoint on a line where no statement starts binds to the next line where one
    // does, and the reply now gives that line. TryFindLine gives it as the bound line, the line a hit stops on.
    [Fact]
    public void TryFindLine_OnALineWhereNoStatementStarts_BindsToTheNextLineWhereOneDoes()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);
        MethodInfo fixture = typeof(SymbolReaderTests).GetMethod(nameof(GapFixture), BindingFlags.NonPublic | BindingFlags.Static)!;
        string source = sym!.TryGetLine(fixture.MetadataToken, ilOffset: 0)!.Value.File;
        int marker = Array.FindIndex(File.ReadAllLines(source), l => l.Contains("AFTER_THE_" + "GAP", StringComparison.Ordinal)) + 1;
        Assert.True(marker > 0, $"The marker is in {source}.");

        Assert.True(sym.TryFindLine("SymbolReaderTests.cs", marker - 1, out int token, out _, out int boundLine));

        Assert.Equal(marker, boundLine);
        Assert.Equal(fixture.MetadataToken, token);
    }

    // A file this module was built from, at a line after its last statement: the PDB names the file, and TryFindLine finds
    // no line. DebugSession refuses such a breakpoint, and leaves pending one at a file no loaded module's PDB names.
    [Fact]
    public void HasDocument_NamesTheFilesTheModuleWasBuiltFrom_ThoughTryFindLineFindsNoLineAfterTheLast()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);

        Assert.True(sym!.HasDocument("SymbolReaderTests.cs"));
        Assert.False(sym.TryFindLine("SymbolReaderTests.cs", 1_000_000, out _, out _, out _));
        Assert.False(sym.HasDocument("NoSuchSourceFile.cs"));
    }

    [Fact]
    public void StepRanges_NonMethodToken_AreNone()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);

        Assert.Empty(sym!.StepRanges(0x02000001, 0, 100));
    }

    [Fact]
    public void TryGetLine_NonMethodToken_ReturnsNull()
    {
        using SymbolReader? sym = SymbolReader.TryOpen(typeof(SymbolReaderTests).Assembly.Location);
        Assert.NotNull(sym);

        // 0x02xxxxxx is a TypeDef token, not an mdMethodDef.
        Assert.Null(sym!.TryGetLine(0x02000001, 0));
    }

    [Theory]
    [InlineData("/repo/src/Turtle/Buffer.cs", "Buffer.cs", true)]
    [InlineData("/repo/src/Turtle/Buffer.cs", "src/Turtle/Buffer.cs", true)]
    [InlineData("/repo/src/Turtle/Buffer.cs", "./Turtle/buffer.cs", true)]
    [InlineData("/private/tmp/x/Program.cs", "/tmp/x/Program.cs", true)]        // macOS: /tmp is a link to /private/tmp
    [InlineData(@"C:\repo\src\Turtle\Buffer.cs", "C:/repo/src/Turtle/Buffer.cs", true)]
    [InlineData(@"C:\repo\src\Turtle\Buffer.cs", @"c:\repo\src\Turtle\Buffer.cs", true)]
    [InlineData(@"C:\repo\src\Turtle\Buffer.cs", "src/Turtle/Buffer.cs", true)]
    [InlineData("/repo/src/Turtle/TextBuffer.cs", "Buffer.cs", false)]
    [InlineData("/repo/src/Buffer.cs/Other.cs", "Buffer.cs", false)]
    [InlineData("/repo/src/Turtle/Buffer.cs", "", false)]
    public void ASourceFile_IsNamedFromItsEnd_ByWholeParts_InEitherSlash(string document, string written, bool named)
        => Assert.Equal(named, SymbolReader.Names(document, written));
}
