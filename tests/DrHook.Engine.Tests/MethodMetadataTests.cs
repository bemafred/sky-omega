// MethodMetadata is pure file-based PE-metadata reading, so it is unit-testable WITHOUT a live
// debuggee: the test reads THIS test assembly's own metadata for fixture methods whose signatures
// it controls. Deterministic, CI-safe — the same testability bar as SymbolReaderTests. Guards the
// argument-name fidelity fix: a STATIC method's argument 0 is its first declared parameter (NOT
// "this"), and an instance method's argument 0 IS "this" (the EngineSteppingSession.cs positional
// "this"/argN placeholder mislabelled static-method arguments — every top-level-program local
// function and static helper hit it).

using System.Reflection;
using System.Collections.Generic;
using System.Linq;
using SkyOmega.DrHook.Engine;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

public sealed class MethodMetadataTests
{
    // Static fixture: no receiver, so argument 0 is the first declared parameter (seed), not "this".
    private static long StaticFixture(int seed, long factor) => seed * factor;

    // Instance fixture: argument 0 is "this", then the declared parameters. The readonly initialized
    // field keeps it a genuine instance method (can't be made static) without tripping CS0649.
    private readonly int _bias = 10;
    private int InstanceFixture(int delta, int times) => _bias + delta * times;

    private static int TokenOf(string name, BindingFlags flags) =>
        typeof(MethodMetadataTests).GetMethod(name, flags)!.MetadataToken;

    [Fact]
    public void ArgumentNames_StaticMethod_HasNoThis_AndRealParamNames()
    {
        string module = typeof(MethodMetadataTests).Assembly.Location;
        IReadOnlyList<string> names = MethodMetadata.ArgumentNames(
            module, TokenOf(nameof(StaticFixture), BindingFlags.NonPublic | BindingFlags.Static));

        Assert.Equal(new[] { "seed", "factor" }, names);
        Assert.DoesNotContain("this", names);
    }

    [Fact]
    public void ArgumentNames_InstanceMethod_LeadsWithThis_ThenRealParamNames()
    {
        string module = typeof(MethodMetadataTests).Assembly.Location;
        IReadOnlyList<string> names = MethodMetadata.ArgumentNames(
            module, TokenOf(nameof(InstanceFixture), BindingFlags.NonPublic | BindingFlags.Instance));

        Assert.Equal(new[] { "this", "delta", "times" }, names);
    }

    // Generic: its signature says how many type parameters it has before how many parameters.
    private static T GenericFixture<T, U>(T first, U second) => second is T other ? other : first;

    // `Add` uses a variable of the method around it, and the compiler hands it that method's closure after its own parameter.
    private static int LocalFunctionFixture(int start)
    {
        int total = start;
        return Add(2) + total;
        int Add(int n) => total += n;
    }

    [Fact]
    public void ArgumentNames_GenericMethod_AreItsParameters()
    {
        Assert.Equal(2, GenericFixture(1, 2));
        Assert.Equal(new[] { "first", "second" }, MethodMetadata.ArgumentNames(typeof(MethodMetadataTests).Assembly.Location, TokenOf(nameof(GenericFixture), BindingFlags.NonPublic | BindingFlags.Static)));
    }

    // The closure has no row in the Param table, only a place in the signature (finding 173).
    [Fact]
    public void ArgumentNames_OfALocalFunctionThatUsesTheMethodsVariables_CountItsClosure_WhichHasNoName()
    {
        Assert.Equal(6, LocalFunctionFixture(1));
        MethodInfo add = typeof(MethodMetadataTests).GetMethods(BindingFlags.NonPublic | BindingFlags.Static).Single(m => m.Name.Contains("g__Add|", StringComparison.Ordinal));

        Assert.Equal(new[] { "n", "" }, MethodMetadata.ArgumentNames(typeof(MethodMetadataTests).Assembly.Location, add.MetadataToken));
    }

    [Fact]
    public void ArgumentNames_NonMethodToken_ReturnsEmpty()
    {
        string module = typeof(MethodMetadataTests).Assembly.Location;
        // 0x02xxxxxx is a TypeDef token, not an mdMethodDef.
        Assert.Empty(MethodMetadata.ArgumentNames(module, 0x02000001));
    }

    [Fact]
    public void ArgumentNames_MissingModule_ReturnsEmpty()
    {
        Assert.Empty(MethodMetadata.ArgumentNames("/no/such/module.dll", 0x06000001));
    }

    // ─── Finding methods by the name one would write ───────────────────────────

    private static class Named
    {
        public static int Same(int one) => one;
        public static int Same(string one, string two) => one.Length + two.Length;
        public static int WithLocal() { return Inner(2); static int Inner(int x) => x; }
        public interface IHasNoBody { int Same(); }
        public sealed class Box<T> { public Box(T content) { Content = content; } public T Content { get; } }
    }

    [Theory]
    [InlineData("Named.Same", "MethodMetadataTests.Named.Same(one) MethodMetadataTests.Named.Same(one, two)")]
    [InlineData("SkyOmega.DrHook.Engine.Tests.MethodMetadataTests.Named.Same", "MethodMetadataTests.Named.Same(one) MethodMetadataTests.Named.Same(one, two)")]
    [InlineData("Named.Inner", "MethodMetadataTests.Named.Inner(x)")]
    [InlineData("Box.ctor", "MethodMetadataTests.Named.Box..ctor(content)")]
    [InlineData("Box..ctor", "MethodMetadataTests.Named.Box..ctor(content)")]
    [InlineData("Box.get_Content", "MethodMetadataTests.Named.Box.get_Content()")]
    [InlineData("med.Same", "")]        // a type's name is matched whole
    [InlineData("Named.same", "")]
    public void FindMethods_TakesTheNameFromItsEnd_WithEveryOverload(string name, string expected)
    {
        IReadOnlyList<MethodMetadata.FoundMethod> found = MethodMetadata.FindMethods(typeof(MethodMetadataTests).Assembly.Location, name);
        Assert.Equal(expected, string.Join(" ", found.Select(m => m.Display.Replace("SkyOmega.DrHook.Engine.Tests.", ""))));
        Assert.All(found, m => Assert.Equal(0x06, m.Token >> 24));
    }
}
