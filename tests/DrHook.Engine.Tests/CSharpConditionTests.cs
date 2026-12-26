// Unit tests for the pure logic of CSharpCondition (the Roslyn-based expression walker that turns
// a condition string into a Func<IEvalContext, bool>). The end-to-end conditional-breakpoint flow
// (BreakpointPolicy.Condition evaluated at each hit on the caller thread inside
// DebugSession.WaitForStop) is validated live by probes 22-25; here we pin the parser/walker
// arithmetic against a fake IMemberResolver + IEvalContext so refactors can't drift without notice.

using System;
using System.Collections.Generic;
using SkyOmega.DrHook.Engine;
using SkyOmega.DrHook.Engine.Expressions;
using Xunit;

namespace SkyOmega.DrHook.Engine.Tests;

public sealed class CSharpConditionTests
{
    const int ELEMENT_TYPE_I4 = 0x08;
    const int ELEMENT_TYPE_BOOLEAN = 0x02;

    // ─── Locals (identifier resolution) ────────────────────────────────────────

    [Theory]
    [InlineData(3, true)]
    [InlineData(4, false)]
    public void Local_Equality_AgainstLiteral(int actual, bool expected)
    {
        var predicate = CSharpCondition.Compile("value == 3", new NullMemberResolver());
        var ctx = new FakeEvalContext(Locals: new() { L("value", actual) });
        Assert.Equal(expected, predicate(ctx));
    }

    [Fact]
    public void Local_NotFound_ThrowsInvalidOperation()
    {
        var predicate = CSharpCondition.Compile("missing == 1", new NullMemberResolver());
        var ctx = new FakeEvalContext(Locals: new());
        var ex = Assert.Throws<InvalidOperationException>(() => predicate(ctx));
        Assert.Contains("missing", ex.Message);
    }

    [Fact]
    public void Local_WithoutPrimitive_ThrowsInvalidOperation()
    {
        // A null reference compared with a number: a fault, saying which.
        var predicate = CSharpCondition.Compile("obj == 1", new NullMemberResolver());
        var ctx = new FakeEvalContext(Locals: new() { new LocalValue("obj", 0x12 /*Class*/, RawValue: null) });
        var ex = Assert.Throws<InvalidOperationException>(() => predicate(ctx));
        Assert.Contains("obj", ex.Message);
    }

    // ─── Text, null and objects ────────────────────────────────────────────────

    [Theory]
    [InlineData("text == \"twelve\"", "twelve", true)]
    [InlineData("text == \"twelve\"", "Twelve", false)]
    [InlineData("text != \"twelve\"", "eleven", true)]
    [InlineData("text == null", null, true)]
    [InlineData("text == null", "", false)]
    [InlineData("text == \"twelve\"", null, false)]
    [InlineData("text != null", "eleven", true)]
    [InlineData("null != text", "eleven", true)]
    [InlineData("text != null", null, false)]
    public void AText_ComparesByItsContent_AndWithNull(string condition, string? text, bool expected)
    {
        var predicate = CSharpCondition.Compile(condition, new NullMemberResolver());
        Assert.Equal(expected, predicate(new FakeEvalContext(Locals: new() { new LocalValue("text", 0x0E, RawValue: null, StringValue: text) })));
    }

    [Fact]
    public void AnObject_ComparesWithNull_AndWithNothingElse()
    {
        var order = new LocalValue("order", 0x12, RawValue: null, HasChildren: true, TypeName: "Shop.Order");
        var none = new LocalValue("order", 0x12, RawValue: null);

        Assert.False(CSharpCondition.Compile("order == null", new NullMemberResolver())(new FakeEvalContext(Locals: new() { order })));
        Assert.True(CSharpCondition.Compile("order == null", new NullMemberResolver())(new FakeEvalContext(Locals: new() { none })));
        var ex = Assert.Throws<InvalidOperationException>(() => CSharpCondition.Compile("order == 7", new NullMemberResolver())(new FakeEvalContext(Locals: new() { order })));
        Assert.Contains("an object (Shop.Order)", ex.Message);
    }

    [Fact]
    public void AStruct_IsAFault_NamingItsType()
    {
        var total = new LocalValue("total", 0x11, RawValue: null, HasChildren: true, TypeName: "System.Decimal");
        var ex = Assert.Throws<InvalidOperationException>(() => CSharpCondition.Compile("total == 7", new NullMemberResolver())(new FakeEvalContext(Locals: new() { total })));
        Assert.Contains("System.Decimal", ex.Message);
    }

    [Theory]
    [InlineData("order.Ratio > 1", 1.4, true)]     // until 2026-12-26 false: 1.4 was made a whole number, 1, for the comparison
    [InlineData("order.Ratio == 100", 99.95, false)]
    [InlineData("100 == order.Ratio", 99.95, false)]
    [InlineData("order.Ratio == 100", 100.0, true)]
    public void AMembersNumber_KeepsItsFraction_AgainstAWholeNumber(string condition, double ratio, bool expected)
        => Assert.Equal(expected, CSharpCondition.Compile(condition, new OneMember(() => new ArgumentValue(0x0D, ratio)))(new FakeEvalContext(Locals: new())));

    [Theory]
    [InlineData("total > 99", true)]
    [InlineData("total == 100", false)]
    [InlineData("total == 99.95", true)]
    [InlineData("order.Total == 100", false)]
    [InlineData("order.Total == total", true)]
    public void ADecimal_IsCompared_Exactly(string condition, bool expected)
        => Assert.Equal(expected, CSharpCondition.Compile(condition, new OneMember(() => new ArgumentValue(0x11, 99.95m)))(new FakeEvalContext(Locals: new() { new LocalValue("total", 0x11, 99.95m) })));

    [Theory]
    [InlineData("none == null", true)]
    [InlineData("none == 42", false)]
    [InlineData("none != 42", true)]
    [InlineData("none > 0", false)]
    public void ANullableWithoutAValue_IsANull_AndNoNumber(string condition, bool expected)
        => Assert.Equal(expected, CSharpCondition.Compile(condition, new NullMemberResolver())(new FakeEvalContext(Locals: new() { new LocalValue("none", 0x11, null, TypeName: "System.Nullable<Int32>") })));

    [Fact]
    public void TwoMembers_AreComparedByTheirValues()
        => Assert.True(CSharpCondition.Compile("a.Count == b.Count", new OneMember(() => new ArgumentValue(ELEMENT_TYPE_I4, 3)))(new FakeEvalContext(Locals: new())));

    [Fact]
    public void AName_MayHaveAnotherTypeAtTheNextHit()
    {
        // One exception breakpoint stops in many methods, and one function breakpoint in several overloads. Until 2026-12-23 the
        // types of the first hit were kept for all.
        var predicate = CSharpCondition.Compile("value == other", new NullMemberResolver());
        Assert.True(predicate(new FakeEvalContext(Locals: new() { L("value", 3), L("other", 3) })));
        Assert.False(predicate(new FakeEvalContext(Locals: new() { new LocalValue("value", 0x0E, null, "a"), new LocalValue("other", 0x0E, null, "b") })));
        Assert.True(predicate(new FakeEvalContext(Locals: new() { L("value", 4), L("other", 4) })));
    }

    // ─── Arguments (identifier resolution by real parameter name) ──────────────

    [Theory]
    [InlineData(7, true)]
    [InlineData(3, false)]
    public void Argument_Equality_AgainstLiteral(int actual, bool expected)
    {
        // A condition can reference a parameter by its real name — not just locals.
        var predicate = CSharpCondition.Compile("seed == 7", new NullMemberResolver());
        var ctx = new FakeEvalContext(Locals: new(),
            Arguments: new() { new ArgumentValue(ELEMENT_TYPE_I4, RawValue: actual, Name: "seed") });
        Assert.Equal(expected, predicate(ctx));
    }

    [Theory]
    [InlineData(4, true)]
    [InlineData(3, false)]
    public void Argument_Modulo_GatesOnParameterValue(int actual, bool expected)
    {
        // The %-gating pattern applied to an argument: fire only when index % 2 == 0.
        var predicate = CSharpCondition.Compile("index % 2 == 0", new NullMemberResolver());
        var ctx = new FakeEvalContext(Locals: new(),
            Arguments: new() { new ArgumentValue(ELEMENT_TYPE_I4, RawValue: actual, Name: "index") });
        Assert.Equal(expected, predicate(ctx));
    }

    [Fact]
    public void Local_Shadows_SameNamedArgument()
    {
        // A local and an argument sharing a name: the local (inner scope) wins.
        var predicate = CSharpCondition.Compile("x == 1", new NullMemberResolver());
        var ctx = new FakeEvalContext(
            Locals: new() { L("x", 1) },
            Arguments: new() { new ArgumentValue(ELEMENT_TYPE_I4, RawValue: 2, Name: "x") });
        Assert.True(predicate(ctx));
    }

    [Fact]
    public void Identifier_NeitherLocalNorArgument_Throws()
    {
        var predicate = CSharpCondition.Compile("ghost == 1", new NullMemberResolver());
        var ctx = new FakeEvalContext(Locals: new(),
            Arguments: new() { new ArgumentValue(ELEMENT_TYPE_I4, RawValue: 5, Name: "real") });
        var ex = Assert.Throws<InvalidOperationException>(() => predicate(ctx));
        Assert.Contains("ghost", ex.Message);
    }

    // ─── Binary comparisons (typed operands via System.Linq.Expressions.MakeBinary) ──────────

    [Theory]
    [InlineData("value == 5", 5, true)]
    [InlineData("value == 5", 4, false)]
    [InlineData("value != 5", 5, false)]
    [InlineData("value != 5", 4, true)]
    [InlineData("value < 5",  4, true)]
    [InlineData("value < 5",  5, false)]
    [InlineData("value > 5",  6, true)]
    [InlineData("value > 5",  5, false)]
    [InlineData("value <= 5", 5, true)]
    [InlineData("value <= 5", 6, false)]
    [InlineData("value >= 5", 5, true)]
    [InlineData("value >= 5", 4, false)]
    public void BinaryComparisons(string expr, int actual, bool expected)
    {
        var predicate = CSharpCondition.Compile(expr, new NullMemberResolver());
        Assert.Equal(expected, predicate(new FakeEvalContext(Locals: new() { L("value", actual) })));
    }

    // ─── Logical NOT, AND, OR (with short-circuit semantics) ──────────────────

    [Fact]
    public void Not_FlipsBoolean()
    {
        var predicate = CSharpCondition.Compile("!(value == 3)", new NullMemberResolver());
        Assert.True(predicate(new FakeEvalContext(Locals: new() { L("value", 4) })));
        Assert.False(predicate(new FakeEvalContext(Locals: new() { L("value", 3) })));
    }

    [Fact]
    public void And_ShortCircuit_DoesNotEvaluateRightSideOnFalseLeft()
    {
        // Right side references a local that doesn't exist — if evaluated, would throw.
        // Short-circuit means the predicate returns false without touching the right side.
        var predicate = CSharpCondition.Compile("value == 3 && missing == 1", new NullMemberResolver());
        Assert.False(predicate(new FakeEvalContext(Locals: new() { L("value", 4) })));
    }

    [Fact]
    public void Or_ShortCircuit_DoesNotEvaluateRightSideOnTrueLeft()
    {
        var predicate = CSharpCondition.Compile("value == 3 || missing == 1", new NullMemberResolver());
        Assert.True(predicate(new FakeEvalContext(Locals: new() { L("value", 3) })));
    }

    // ─── Parenthesized passthrough ────────────────────────────────────────────

    [Fact]
    public void Parenthesized_PassesThroughEvaluation()
    {
        var predicate = CSharpCondition.Compile("(value == 3)", new NullMemberResolver());
        Assert.True(predicate(new FakeEvalContext(Locals: new() { L("value", 3) })));
    }

    // ─── Member access via IMemberResolver ────────────────────────────────────

    [Fact]
    public void MemberAccess_DelegatesToResolver()
    {
        var resolver = new FakeMemberResolver();
        resolver.Provide("box", "Size", new ArgumentValue(ELEMENT_TYPE_I4, RawValue: 42));
        var predicate = CSharpCondition.Compile("box.Size == 42", resolver);
        Assert.True(predicate(new FakeEvalContext(Locals: new() { new LocalValue("box", 0x12 /*Class*/, RawValue: null) })));
        Assert.Equal(("box", "Size"), resolver.LastResolved);
    }

    [Fact]
    public void MemberAccess_ResolverFails_ThrowsInvalidOperation()
    {
        var resolver = new FakeMemberResolver(failingStatus: EvalStatus.Held);
        var predicate = CSharpCondition.Compile("box.Size == 42", resolver);
        var ex = Assert.Throws<InvalidOperationException>(()
            => predicate(new FakeEvalContext(Locals: new() { new LocalValue("box", 0x12, RawValue: null) })));
        Assert.Contains("Held", ex.Message);
    }

    [Fact]
    public void AMemberOfWhatIsNoVariable_ThrowsNotSupported()
    {
        // Roslyn parses "(1).ToString" as a member access whose operand is a numeric literal.
        var predicate = CSharpCondition.Compile("(1).ToString == 1", new NullMemberResolver());
        var ex = Assert.Throws<NotSupportedException>(()
            => predicate(new FakeEvalContext(Locals: new())));
        Assert.Contains("'(1)' is not a variable with members after it", ex.Message);
    }

    // ─── Members of members, and a text's methods (finding 166) ───────────────

    static ArgumentValue Text(string? text) => new(0x0E, null, text);
    static LocalValue TextLocal(string name, string? text) => new(name, 0x0E, null, text);

    [Theory]
    [InlineData("order.Customer.Name == \"Ada\"", "Customer.Name")]
    [InlineData("order.Customer?.Name == \"Ada\"", "Customer?.Name")]
    [InlineData("order?.Customer?.Name == \"Ada\"", "?.Customer?.Name")]
    [InlineData("order?.Customer.Name == \"Ada\"", "?.Customer.Name")]
    [InlineData("order.Customer.Name.StartsWith(\"A\")", "Customer.Name")]
    [InlineData("order.Customer?.Name.StartsWith(\"A\") == true", "Customer?.Name")]
    [InlineData("order?.Name?.StartsWith(\"A\") == true", "?.Name")]
    [InlineData("order.Customer.Name.Trim().Length == 3", "Customer.Name")]
    public void AChain_IsAskedForAsItIsWritten(string expression, string asked)
    {
        var resolver = new FakeMemberResolver();
        resolver.Provide("order", asked, Text("Ada"));
        Assert.True(CSharpCondition.Compile(expression, resolver)(new FakeEvalContext(new() { new LocalValue("order", 0x12, null, HasChildren: true, TypeName: "Order") })));
        Assert.Equal(("order", asked), resolver.LastResolved);
    }

    [Theory]
    [InlineData("name.StartsWith(\"Ada\")", true)]
    [InlineData("name.StartsWith(\"ada\")", false)]
    [InlineData("name.StartsWith('A')", true)]
    [InlineData("name.StartsWith(first)", true)]
    [InlineData("name.StartsWith(\"ada\", StringComparison.OrdinalIgnoreCase)", true)]
    [InlineData("name.EndsWith(\"lace\") && name.EndsWith('e') && !name.EndsWith(\"LACE\") && name.EndsWith(\"LACE\", System.StringComparison.OrdinalIgnoreCase)", true)]
    [InlineData("name.Contains(\"Love\") && name.Contains(' ') && !name.Contains(\"love\") && name.Contains(\"love\", StringComparison.OrdinalIgnoreCase)", true)]
    [InlineData("name.Equals(\"Ada Lovelace\") && !name.Equals(null) && name.Equals(\"ada lovelace\", StringComparison.OrdinalIgnoreCase)", true)]
    [InlineData("name.IndexOf(\"Love\") == 4 && name.IndexOf('x') < 0 && name.IndexOf(\"LOVE\", StringComparison.OrdinalIgnoreCase) == 4", true)]
    [InlineData("name.ToLower().Contains(\"love\") && name.ToUpperInvariant() == \"ADA LOVELACE\" && padded.Trim() == first", true)]
    [InlineData("string.IsNullOrEmpty(nothing) && string.IsNullOrEmpty(\"\") && !string.IsNullOrEmpty(name) && String.IsNullOrWhiteSpace(\" \")", true)]
    [InlineData("nothing?.StartsWith(\"A\") == true", false)]
    [InlineData("nothing?.StartsWith(\"A\") == null", true)]
    [InlineData("nothing?.Trim().StartsWith(\"A\") == null", true)]
    [InlineData("name?.Trim().StartsWith(\"A\") == true", true)]
    [InlineData("nothing != null && nothing.StartsWith(\"A\")", false)]
    public void ATextsMethods_AreWorkedOutHere(string expression, bool expected)
        => Assert.Equal(expected, CSharpCondition.Compile(expression, new NullMemberResolver())(
            new FakeEvalContext(new() { TextLocal("name", "Ada Lovelace"), TextLocal("first", "Ada"), TextLocal("padded", " Ada "), TextLocal("nothing", null) })));

    [Theory]
    [InlineData("nothing.StartsWith(\"A\")", "'nothing' is null, so it has no StartsWith")]
    [InlineData("nothing?.StartsWith(\"A\")", "neither true nor false")]
    [InlineData("name", "'name' is a String, neither true nor false")]
    [InlineData("name.Substring(1) == \"da\"", "Substring(Int32) is not a method DrHook works out")]
    [InlineData("name.StartsWith(nothing)", "StartsWith(null)")]
    [InlineData("number.Equals(1)", "'number' is a Int64, not a text")]
    [InlineData("string.Concat(name, name) == name", "string.Concat is not a method DrHook works out")]
    public void WhatHasNoAnswer_IsAFault_NeverFalse(string expression, string told)
        => Assert.Contains(told, Assert.Throws<InvalidOperationException>(() => CSharpCondition.Compile(expression, new NullMemberResolver())(
            new FakeEvalContext(new() { TextLocal("name", "Ada"), TextLocal("nothing", null), L("number", 1) }))).Message);

    // At an exception's stop `ex` is no variable, and its chain is asked for too.
    [Fact]
    public void AChainOfNoVariable_IsAskedFor()
    {
        var resolver = new FakeMemberResolver();
        resolver.Provide("ex", "InnerException.Message", Text("cause"));
        Assert.True(CSharpCondition.Compile("ex.InnerException.Message == \"cause\" && ex.InnerException.Message.EndsWith(\"se\")", resolver)(new FakeEvalContext(new())));
    }

    // ─── An enum's member by its name (finding 164) ───────────────────────────

    static readonly (string, object)[] Days = [("Sunday", 0), ("Monday", 1), ("Friday", 5)];
    static LocalValue Day(string name, object? number, string type = "System.DayOfWeek") => new(name, 0x11, number, TypeName: type, EnumMembers: number is null ? null : Days);

    [Theory]
    [InlineData("day == DayOfWeek.Friday", true)]
    [InlineData("DayOfWeek.Friday == day", true)]
    [InlineData("day != System.DayOfWeek.Friday", false)]
    [InlineData("DayOfWeek.Monday < day", true)]
    [InlineData("day < DayOfWeek.Monday", false)]
    [InlineData("day == 5 && day + 1 == 6", true)]
    [InlineData("none == DayOfWeek.Friday", false)]
    [InlineData("none != DayOfWeek.Friday", true)]
    [InlineData("day == same", true)]
    public void AnEnumsMember_GoesByItsName(string expression, bool expected)
        => Assert.Equal(expected, CSharpCondition.Compile(expression, new FakeMemberResolver())(new FakeEvalContext(
            new() { Day("day", 5), Day("none", null, "System.Nullable<System.DayOfWeek>"), Day("same", 5, "System.Nullable<System.DayOfWeek>") })));

    [Theory]
    [InlineData("day == DayOfWeek.Fridy", "System.DayOfWeek has no member 'Fridy'. It has: Sunday, Monday, Friday")]
    [InlineData("day == Colour.Red", "'day' is a System.DayOfWeek, not a Colour")]
    [InlineData("day == OfWeek.Friday", "not a OfWeek")]
    [InlineData("day == colour", "'day' is a System.DayOfWeek and 'colour' a Colour")]
    [InlineData("number == DayOfWeek.Friday", "'DayOfWeek' is no variable at this stop, and 'number' is no enum's value")]
    public void AWrongEnumName_IsAFault_NeverFalse(string expression, string told)
        => Assert.Contains(told, Assert.Throws<InvalidOperationException>(() => CSharpCondition.Compile(expression, new FakeMemberResolver())(
            new FakeEvalContext(new() { Day("day", 5), Day("colour", 5, "Colour"), L("number", 5) }))).Message);

    // At an exception's stop `ex` is no variable either.
    [Fact]
    public void AMemberOfNoVariable_IsStillAskedFor()
    {
        var resolver = new FakeMemberResolver();
        resolver.Provide("ex", "Code", new ArgumentValue(ELEMENT_TYPE_I4, 42));
        resolver.Provide("ex", "Day", new ArgumentValue(0x11, 5, TypeName: "System.DayOfWeek", EnumMembers: Days));
        Assert.True(CSharpCondition.Compile("ex.Code == 42 && 41 < ex.Code && ex.Day == day", resolver)(new FakeEvalContext(new() { Day("day", 5) })));
    }

    // ─── Arithmetic (ADR-010 Increment 7: typed Expression.MakeBinary on typed operands) ─────

    [Theory]
    [InlineData("value + 1 == 4",  3, true)]
    [InlineData("value + 1 == 5",  3, false)]
    [InlineData("value - 1 == 2",  3, true)]
    [InlineData("value * 2 == 6",  3, true)]
    [InlineData("value / 2 == 1",  3, true)]
    [InlineData("value % 2 == 1",  3, true)]
    public void Arithmetic_OperatorsProduceTypedResults(string expr, int value, bool expected)
    {
        // The substrate compiles `value + 1 == 4` as Equal(Add(Convert(rawCall,int), Constant(1,int)), Constant(4,int)) → bool.
        // No long-flattening: int + int → int, then compared with int → bool.
        var predicate = CSharpCondition.Compile(expr, new NullMemberResolver());
        Assert.Equal(expected, predicate(new FakeEvalContext(Locals: new() { L("value", value) })));
    }

    // ─── Unsupported syntax (the parser accepts, the walker rejects) ─────────────────────────

    [Fact]
    public void ConditionalExpression_ThrowsNotSupported()
    {
        // "value > 0 ? 1 : 0" — ConditionalExpressionSyntax is outside the walker's supported set.
        var predicate = CSharpCondition.Compile("value > 0 ? 1 : 0", new NullMemberResolver());
        var ex = Assert.Throws<NotSupportedException>(()
            => predicate(new FakeEvalContext(Locals: new() { L("value", 3) })));
        Assert.Contains("unsupported expression", ex.Message);
    }

    // ─── Null arguments ───────────────────────────────────────────────────────

    [Fact]
    public void Compile_NullExpression_ThrowsArgumentNull()
        => Assert.Throws<ArgumentNullException>(() => CSharpCondition.Compile(null!, new NullMemberResolver()));

    [Fact]
    public void Compile_NullResolver_ThrowsArgumentNull()
        => Assert.Throws<ArgumentNullException>(() => CSharpCondition.Compile("value == 1", null!));

    // ─── Test helpers ─────────────────────────────────────────────────────────

    static LocalValue L(string name, long value) => new(name, ELEMENT_TYPE_I4, value);

    private sealed record FakeEvalContext(List<LocalValue> Locals, List<ArgumentValue>? Arguments = null) : IEvalContext
    {
        IReadOnlyList<LocalValue> IEvalContext.Locals => Locals;
        IReadOnlyList<ArgumentValue> IEvalContext.Arguments => Arguments ?? new();
    }

    /// <summary>Member resolver that fails every call with the configured status. Used by tests that
    /// don't exercise member access (the resolver should never be touched) or that assert on
    /// fault propagation.</summary>
    private sealed class NullMemberResolver : IMemberResolver
    {
        public EvalStatus TryEvalMemberCall(string thisLocalName, string memberName, TimeSpan timeout, out ArgumentValue result)
        {
            result = default;
            throw new InvalidOperationException("NullMemberResolver: TryEvalMemberCall was unexpectedly invoked by a test that should not require member resolution.");
        }
    }

    /// <summary>Member resolver with explicit (thisLocal, member) → ArgumentValue mappings.</summary>
    private sealed class FakeMemberResolver : IMemberResolver
    {
        readonly Dictionary<(string, string), ArgumentValue> _provided = new();
        readonly EvalStatus _failingStatus;
        public (string, string)? LastResolved { get; private set; }

        public FakeMemberResolver(EvalStatus failingStatus = EvalStatus.Completed) => _failingStatus = failingStatus;

        public void Provide(string thisLocal, string member, ArgumentValue value)
            => _provided[(thisLocal, member)] = value;

        public EvalStatus TryEvalMemberCall(string thisLocalName, string memberName, TimeSpan timeout, out ArgumentValue result)
        {
            LastResolved = (thisLocalName, memberName);
            if (_failingStatus != EvalStatus.Completed)
            {
                result = default;
                return _failingStatus;
            }
            if (_provided.TryGetValue((thisLocalName, memberName), out result))
                return EvalStatus.Completed;
            result = default;
            return EvalStatus.SetupFailed;
        }
    }

    /// <summary>Every member of every object has this value, read anew each time.</summary>
    private sealed class OneMember(Func<ArgumentValue> read) : IMemberResolver
    {
        public EvalStatus TryEvalMemberCall(string thisLocalName, string memberName, TimeSpan timeout, out ArgumentValue result)
        {
            result = read();
            return EvalStatus.Completed;
        }
    }
}
