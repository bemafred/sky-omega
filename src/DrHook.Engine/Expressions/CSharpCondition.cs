using System.Collections.Concurrent;
using System.Globalization;
using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace SkyOmega.DrHook.Engine.Expressions;

/// <summary>C#-expression compiler over a live <see cref="IMemberResolver"/> + <see cref="IEvalContext"/>.
/// Roslyn parses the expression once; this walker translates the syntax tree into a typed
/// <see cref="System.Linq.Expressions.Expression"/> tree, which <see cref="LambdaExpression.Compile"/>
/// emits as IL into a real delegate. Conditions therefore evaluate at JIT'd-delegate speed,
/// preserving C# operator semantics (typed promotion, short-circuit logic, native arithmetic)
/// without per-hit interpretation. Validated end-to-end by probes 22-25 (findings 30/31/32/34)
/// for conditions, probes 29/30 for templates, and probe 58 for the logpoint surface.
///
/// <para>Scope of the translator (syntax kinds supported):</para>
/// <list type="bullet">
///   <item><see cref="LiteralExpressionSyntax"/> — numeric / boolean / string / char literals,
///         emitted as <c>Expression.Constant</c> with Roslyn's typed token value.</item>
///   <item><see cref="IdentifierNameSyntax"/> — resolves to a local via <see cref="IEvalContext.Locals"/>;
///         the local's CLR type is read from <see cref="LocalValue.RawValue"/>'s runtime type at
///         the schema-bind point, so the operand becomes a typed Expression node.</item>
///   <item><see cref="MemberAccessExpressionSyntax"/> and <c>?.</c> — a variable, or <c>this</c>, and members after it, as many as there are;
///         resolves at evaluation time via <see cref="IMemberResolver.TryEvalMemberCall"/>, and an
///         operator on it is chosen then, by the types both sides have. <c>DayOfWeek.Friday</c> beside an enum's value is that type's
///         member (finding 164); a name that is not its type's, or no member of it, is a fault.</item>
///   <item><see cref="ParenthesizedExpressionSyntax"/> — passthrough.</item>
///   <item><see cref="PrefixUnaryExpressionSyntax"/> — logical NOT (<c>!expr</c>) and unary minus.</item>
///   <item><see cref="BinaryExpressionSyntax"/> — full arithmetic <c>+ - * / %</c>, comparison
///         <c>== != &lt; &gt; &lt;= &gt;=</c>, and short-circuit logical <c>&amp;&amp; ||</c>;
///         operand types widened to a common numeric type via <see cref="Expression.Convert(Expression, Type)"/>.</item>
/// </list>
///
/// <para>Schema acquisition: an invocation of the returned delegate takes the CLR type of each local and argument at
/// the stop (<see cref="LocalValue.RawValue"/>, typed via the substrate's
/// <see cref="Interop.Variables.ReifyPrimitive"/> per CorElementType). The walker is run against this schema and the typed
/// <see cref="LambdaExpression"/> compiled to IL; later hits with the same names and types invoke that delegate at native
/// speed. A hit where a name has another type, as an exception's stop in another method, compiles again.</para>
///
/// <para>Values: a primitive is itself, a string its text. Any other reference is <c>null</c> or an object, which compares
/// with <c>null</c> and renders as its type's name. A struct that is one value to its reader (<c>decimal</c>, the dates) is that value;
/// an enum's is its number, and renders as <c>Friday (5)</c>; a <c>T?</c> is its value or <c>null</c>. Using any other struct is a fault.</para>
///
/// <para>Failures: malformed templates throw <see cref="FormatException"/> at compile-call;
/// unsupported syntax throws <see cref="NotSupportedException"/> at first-hit compilation;
/// missing locals or failed member resolution throw <see cref="InvalidOperationException"/> at
/// evaluation. The <see cref="BreakpointPolicy"/> evaluator in
/// <see cref="DebugSession.WaitForStop(System.TimeSpan)"/>'s policy path catches these and surfaces
/// them via <see cref="StopReason.ConditionError"/> and a fault <see cref="LogRecord"/>
/// (finding 35) — a broken condition is never silently treated as false.</para></summary>
internal static class CSharpCondition
{
    /// <summary>Parse a C# expression into a typed predicate. Returns a delegate that, on first
    /// call, JIT-compiles the typed tree against the call-site's local schema and caches the
    /// result; subsequent calls hit the cached IL-emitted delegate.</summary>
    public static Func<IEvalContext, bool> Compile(string expression, IMemberResolver memberResolver)
    {
        ArgumentNullException.ThrowIfNull(expression);
        ArgumentNullException.ThrowIfNull(memberResolver);
        ExpressionSyntax tree = SyntaxFactory.ParseExpression(expression);
        ThrowOnDiagnostics(tree, $"condition expression: \"{expression}\"");
        Func<IEvalContext, bool>? cached = null;
        Schema? compiledFor = null;
        return ctx =>
        {
            Schema schema = Schema.From(ctx);
            if (cached is null || !schema.HasTheTypesOf(compiledFor!))
            {
                cached = CompileToDelegate<bool>(tree, schema, memberResolver);
                compiledFor = schema;
            }
            return cached(ctx);
        };
    }

    /// <summary>Parse a logpoint template into a typed renderer. The template is literal text
    /// interleaved with <c>{expr}</c> fragments; each fragment is a C# expression compiled by the
    /// same translator as <see cref="Compile"/>. Escape sequences <c>{{</c> and <c>}}</c> produce
    /// literal <c>{</c> and <c>}</c> respectively (matching VS Code's DAP logpoint convention).
    /// Roslyn parses the entire template as a verbatim interpolated string — there is no
    /// hand-rolled brace scanner, so any C# expression Roslyn accepts inside a fragment works.</summary>
    public static Func<IEvalContext, string> CompileTemplate(string template, IMemberResolver memberResolver)
    {
        ArgumentNullException.ThrowIfNull(template);
        ArgumentNullException.ThrowIfNull(memberResolver);

        // Pre-validate the brace structure so we can surface the well-known error messages the
        // upstream tests pin (unmatched, empty fragment) without depending on Roslyn diagnostic text.
        ValidateBraceStructure(template);

        // Wrap as a verbatim interpolated string so Roslyn parses fragments natively via the C# grammar.
        // Verbatim form (`$@"..."`) escapes a `"` of the literal text by doubling; brace literals already use {{/}}
        // in the template, which is Roslyn's own escape convention. A fragment's quotes are C#'s own and stay as they are:
        // until 2026-12-26 they were doubled too, and `{name == "x"}` was refused.
        var quoted = new StringBuilder("$@\"");
        bool inFragment = false, inText = false;
        for (int i = 0; i < template.Length; i++)
        {
            char c = template[i];
            quoted.Append(c);
            if (!inFragment)
            {
                if (c == '"') quoted.Append('"');
                else if (c == '{' && template[i + 1] == '{') quoted.Append(template[++i]);
                else inFragment = c == '{';
            }
            else if (c == '"') inText = !inText;
            else if (c == '}' && !inText) inFragment = false;
        }
        quoted.Append('"');
        ExpressionSyntax tree = SyntaxFactory.ParseExpression(quoted.ToString());
        ThrowOnDiagnostics(tree, $"template: \"{template}\"");
        if (tree is not InterpolatedStringExpressionSyntax interp)
            throw new FormatException($"template did not parse as an interpolated string: \"{template}\"");

        Func<IEvalContext, string>? cached = null;
        Schema? compiledFor = null;
        return ctx =>
        {
            Schema schema = Schema.From(ctx);
            if (cached is null || !schema.HasTheTypesOf(compiledFor!))
            {
                cached = CompileTemplateToDelegate(interp, schema, memberResolver);
                compiledFor = schema;
            }
            return cached(ctx);
        };
    }

    // ─── Schema (per-local CLR type, snapshot at first invocation) ────────────────────────────

    private sealed class Schema
    {
        public IReadOnlyDictionary<string, Type> Locals { get; }
        public IReadOnlyDictionary<string, Type> Arguments { get; }

        private Schema(IReadOnlyDictionary<string, Type> locals, IReadOnlyDictionary<string, Type> args)
        { Locals = locals; Arguments = args; }

        public bool HasVariable(string name) => Locals.ContainsKey(name) || Arguments.ContainsKey(name);

        public static Schema From(IEvalContext ctx)
        {
            Dictionary<string, Type> locals = new(StringComparer.Ordinal);
            foreach (LocalValue l in ctx.Locals)
                locals[l.Name] = l.EnumMembers is null ? TypeOf(l.RawValue, l.StringValue, l.ElementType) : typeof(object);
            // Arguments are keyed by their real source name (this + declared parameters), so a
            // condition or logpoint template can reference a parameter by name — e.g. `index % 2 == 0`
            // or `seed == 7`. A local shadows a same-named argument (locals are the inner scope).
            Dictionary<string, Type> args = new(StringComparer.Ordinal);
            foreach (ArgumentValue a in ctx.Arguments)
                if (a.Name.Length > 0) args[a.Name] = a.EnumMembers is null ? TypeOf(a.RawValue, a.StringValue, a.ElementType) : typeof(object);
            return new Schema(locals, args);
        }

        /// <summary>Whether every name has the type it has in <paramref name="other"/>, and no name is there in one only.</summary>
        public bool HasTheTypesOf(Schema other) => Same(Locals, other.Locals) && Same(Arguments, other.Arguments);

        private static bool Same(IReadOnlyDictionary<string, Type> one, IReadOnlyDictionary<string, Type> two) =>
            one.Count == two.Count && one.All(n => two.TryGetValue(n.Key, out Type? type) && type == n.Value);

        private static Type TypeOf(object? rawValue, string? text, int elementType)
            => rawValue?.GetType() ?? (text is not null ? typeof(string) : ElementTypeToClrType(elementType) ?? typeof(object));
    }

    private static Type? ElementTypeToClrType(int elementType) => elementType switch
    {
        0x02 /* BOOLEAN */ => typeof(bool),
        0x03 /* CHAR    */ => typeof(char),
        0x04 /* I1      */ => typeof(sbyte),
        0x05 /* U1      */ => typeof(byte),
        0x06 /* I2      */ => typeof(short),
        0x07 /* U2      */ => typeof(ushort),
        0x08 /* I4      */ => typeof(int),
        0x09 /* U4      */ => typeof(uint),
        0x0A /* I8      */ => typeof(long),
        0x0B /* U8      */ => typeof(ulong),
        0x0C /* R4      */ => typeof(float),
        0x0D /* R8      */ => typeof(double),
        0x0E /* STRING  */ => typeof(string),
        0x12 /* CLASS   */ => typeof(object),
        0x1C /* OBJECT  */ => typeof(object),
        _                  => null
    };

    // ─── Compile (single expression → typed delegate) ─────────────────────────────────────────

    private static Func<IEvalContext, T> CompileToDelegate<T>(ExpressionSyntax tree, Schema schema, IMemberResolver resolver)
    {
        ParameterExpression ctxParam = Expression.Parameter(typeof(IEvalContext), "ctx");
        TranslationContext tc = new(ctxParam, schema, resolver);
        Expression body = typeof(T) == typeof(bool) ? AsBool(tree, tc) : Coerce(Build(tree, tc), typeof(T));
        return Expression.Lambda<Func<IEvalContext, T>>(body, ctxParam).Compile();
    }

    private static Func<IEvalContext, string> CompileTemplateToDelegate(InterpolatedStringExpressionSyntax interp, Schema schema, IMemberResolver resolver)
    {
        ParameterExpression ctxParam = Expression.Parameter(typeof(IEvalContext), "ctx");
        TranslationContext tc = new(ctxParam, schema, resolver);
        // Build each content node as a Func<IEvalContext, string>; render = concatenate.
        List<Func<IEvalContext, string>> segments = new();
        foreach (InterpolatedStringContentSyntax content in interp.Contents)
        {
            switch (content)
            {
                case InterpolatedStringTextSyntax text:
                    // Roslyn's TextToken.ValueText for interpolated-string content keeps {{ and }}
                    // as-is (only the quote escape "" → " is performed); we unescape brace pairs
                    // here to match the user-facing template convention validated by tests.
                    string literal = text.TextToken.ValueText.Replace("{{", "{").Replace("}}", "}");
                    segments.Add(_ => literal);
                    break;
                case InterpolationSyntax frag:
                    Expression fragmentBody = Build(frag.Expression, tc);
                    // Coerce the fragment value to object then stringify via Convert.ToString(InvariantCulture);
                    // null renders as "null", which an empty text does not.
                    fragmentBody = Coerce(fragmentBody, typeof(object));
                    Func<IEvalContext, object?> fragmentDelegate =
                        Expression.Lambda<Func<IEvalContext, object?>>(fragmentBody, ctxParam).Compile();
                    segments.Add(c =>
                    {
                        object? value = fragmentDelegate(c);
                        return value is null ? "null" : ValueText.Of(value);
                    });
                    break;
                default:
                    throw new NotSupportedException($"unsupported template content: {content.Kind()}");
            }
        }
        return ctx =>
        {
            StringBuilder sb = new();
            foreach (Func<IEvalContext, string> seg in segments) sb.Append(seg(ctx));
            return sb.ToString();
        };
    }

    // ─── Translator (Roslyn ExpressionSyntax → System.Linq.Expressions.Expression) ────────────

    // Bound: what stands before the `?.` whose right side is being built, as `order.Customer?`.
    private sealed record TranslationContext(ParameterExpression CtxParam, Schema Schema, IMemberResolver Resolver, string? Bound = null);

    private static Expression Build(ExpressionSyntax node, TranslationContext tc) => node switch
    {
        LiteralExpressionSyntax lit => BuildLiteral(lit),
        IdentifierNameSyntax or ThisExpressionSyntax or MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } or MemberBindingExpressionSyntax
            => BuildChain(node, tc),
        ConditionalAccessExpressionSyntax conditional => ChainOf(conditional, tc.Bound) is not null ? BuildChain(conditional, tc)
            : Build(conditional.WhenNotNull, tc with { Bound = (ChainOf(conditional.Expression, tc.Bound) ?? throw NotAChain(conditional.Expression)) + "?" }),
        InvocationExpressionSyntax call => BuildTextMethod(call, tc),
        ParenthesizedExpressionSyntax p => Build(p.Expression, tc),
        PrefixUnaryExpressionSyntax u when u.Kind() == SyntaxKind.LogicalNotExpression
            => Expression.Not(AsBool(u.Operand, tc)),
        PrefixUnaryExpressionSyntax u when u.Kind() == SyntaxKind.UnaryMinusExpression
            => Expression.Negate(Build(u.Operand, tc)),
        BinaryExpressionSyntax bin => BuildBinary(bin, tc),
        _ => throw new NotSupportedException($"unsupported expression: {node.Kind()}")
    };

    private static Expression BuildLiteral(LiteralExpressionSyntax lit)
    {
        // Roslyn's Token.Value is the typed boxed literal value (int 42, double 3.14, bool true,
        // string "x", char 'c', or null). Carry that type into the Expression tree.
        object? value = lit.Token.Value;
        Type type = value?.GetType() ?? typeof(object);
        return Expression.Constant(value, type);
    }

    private static Expression BuildIdentifier(string name, TranslationContext tc)
    {
        // If the identifier is a known local OR argument, emit a typed unbox so binary ops see the
        // real CLR type. Otherwise emit an untyped call: ReadIdentifierRaw throws at runtime, but only
        // if reached (short-circuit logical operators may guard the call). The translator must not
        // pre-empt the runtime — that breaks `value == 3 && missing == 1` when value != 3.
        Expression rawCall = Expression.Call(ReadIdentifierRawMethod, tc.CtxParam, Expression.Constant(name));
        if ((tc.Schema.Locals.TryGetValue(name, out Type? clrType) || tc.Schema.Arguments.TryGetValue(name, out clrType))
            && clrType != typeof(object))
            return Expression.Convert(rawCall, clrType);
        return rawCall;
    }

    /// <summary><c>order.Customer?.Name</c> as it is written, when it is a variable and members after it, or null. <paramref name="bound"/> is
    /// what stands before the <c>?.</c> that <paramref name="node"/> is on the right of.</summary>
    private static string? ChainOf(ExpressionSyntax node, string? bound) => node switch
    {
        IdentifierNameSyntax id => id.Identifier.Text,
        ThisExpressionSyntax => "this",
        MemberBindingExpressionSyntax b => bound is null ? null : $"{bound}.{b.Name.Identifier.Text}",
        MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } a => ChainOf(a.Expression, bound) is { } of ? $"{of}.{a.Name.Identifier.Text}" : null,
        ConditionalAccessExpressionSyntax c => ChainOf(c.Expression, bound) is { } before ? ChainOf(c.WhenNotNull, before + "?") : null,
        _ => null,
    };

    private static NotSupportedException NotAChain(ExpressionSyntax node) =>
        new($"'{node}' is not a variable with members after it, and of anything else no member is read but the Length of a text");

    private static Expression BuildChain(ExpressionSyntax node, TranslationContext tc)
    {
        if (ChainOf(node, tc.Bound) is not { } chain)
            return node is MemberAccessExpressionSyntax { Name.Identifier.Text: "Length", Expression: InvocationExpressionSyntax text }
                ? Expression.Call(TextMethodMethod, Coerce(Build(text, tc), typeof(object)), Expression.Constant(text.ToString()), Expression.Constant("Length"), Expression.Constant(Array.Empty<object>()), Expression.Constant(false))
                : throw NotAChain(node is MemberAccessExpressionSyntax of ? of.Expression : node);
        int end = chain.AsSpan().IndexOfAny('?', '.');
        if (end < 0) return BuildIdentifier(chain, tc);
        // The type is only knowable once the member is read at the hit; emit as object, and an operator on it is chosen then.
        return Expression.Call(ResolveMemberMethod, Expression.Constant(tc.Resolver), Expression.Constant(chain[..end]), Expression.Constant(chain[end] == '.' ? chain[(end + 1)..] : chain[end..]));
    }

    private static Expression AsBool(ExpressionSyntax node, TranslationContext tc)
    {
        Expression built = Build(node, tc);
        return built.Type == typeof(bool) ? built : Expression.Call(TrueOrFalseMethod, Coerce(built, typeof(object)), Expression.Constant(node.ToString()));
    }

    private static readonly MethodInfo TrueOrFalseMethod =
        typeof(CSharpCondition).GetMethod(nameof(TrueOrFalse), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static bool TrueOrFalse(object? value, string written) => value switch
    {
        bool answer => answer,
        null or NoValue => throw new InvalidOperationException($"'{written}' is null, neither true nor false. Say which it counts as: {written} == true"),
        _ => throw new InvalidOperationException($"'{written}' is {Described(value)}, neither true nor false"),
    };

    // ─── A text's methods ─────────────────────────────────────────────────────────────────────

    // DrHook has the whole text, and answers for it: no code runs in the target (finding 166).
    private static Expression BuildTextMethod(InvocationExpressionSyntax call, TranslationContext tc)
    {
        Expression arguments = Expression.NewArrayInit(typeof(object), call.ArgumentList.Arguments.Select(a =>
            a.Expression is MemberAccessExpressionSyntax { Expression: var of } named && of.ToString() is "StringComparison" or "System.StringComparison"
                ? Expression.Constant(Enum.TryParse(((MemberAccessExpressionSyntax)a.Expression).Name.Identifier.Text, out StringComparison how) ? how
                    : throw new NotSupportedException($"StringComparison has no member '{((MemberAccessExpressionSyntax)a.Expression).Name}'. It has: {string.Join(", ", Enum.GetNames<StringComparison>())}"), typeof(object))
                : Coerce(Build(a.Expression, tc with { Bound = null }), typeof(object))));
        (Expression receiver, string written, string method, bool afterQuestion) = call.Expression switch
        {
            MemberAccessExpressionSyntax { Expression: var type } known when type.ToString() is "string" or "String" or "System.String"
                => (Expression.Constant(null), "string", "string." + known.Name.Identifier.Text, false),
            MemberAccessExpressionSyntax of => (Coerce(Build(of.Expression, tc), typeof(object)), ChainOf(of.Expression, tc.Bound) ?? of.Expression.ToString(), of.Name.Identifier.Text, false),
            MemberBindingExpressionSyntax bound when tc.Bound is { } before
                => (Coerce(BuildChain(SyntaxFactory.ParseExpression(before[..^1]), tc with { Bound = null }), typeof(object)), before[..^1], bound.Name.Identifier.Text, true),
            _ => throw new NotSupportedException($"'{call}' calls a method of the program's, which a condition does not"),
        };
        return Expression.Call(TextMethodMethod, receiver, Expression.Constant(written), Expression.Constant(method), arguments, Expression.Constant(afterQuestion));
    }

    private static readonly MethodInfo TextMethodMethod =
        typeof(CSharpCondition).GetMethod(nameof(TextMethod), BindingFlags.Static | BindingFlags.NonPublic)!;

    private const string TextMethods = "StartsWith, EndsWith, Contains, Equals, IndexOf, Trim, ToUpper, ToLower, ToUpperInvariant, ToLowerInvariant, string.IsNullOrEmpty and string.IsNullOrWhiteSpace";

    private static object? TextMethod(object? of, string written, string method, object?[] arguments, bool afterQuestion)
    {
        arguments = Array.ConvertAll(arguments, a => a is NoValue ? null : a);
        switch (method, arguments)
        {
            case ("string.IsNullOrEmpty", [null or string]): return string.IsNullOrEmpty((string?)arguments[0]);
            case ("string.IsNullOrWhiteSpace", [null or string]): return string.IsNullOrWhiteSpace((string?)arguments[0]);
        }
        if (of is NoValue { TypeName: null } || of is null && afterQuestion) return new NoValue(null); // a ?. before it met a null
        if (of is null && written != "string") throw new InvalidOperationException($"'{written}' is null, so it has no {method}. With ?. it is asked only of one that is not: {written}?.{method}(…) == true");
        if (of is not string text)
            throw new InvalidOperationException(written == "string" ? $"{method} is not a method DrHook works out here. It works out: {TextMethods}"
                : $"'{written}' is {Described(of)}, not a text: a condition calls a text's methods and no others");
        return (method, arguments) switch
        {
            ("Length", []) => text.Length,
            ("StartsWith", [string s]) => text.StartsWith(s, StringComparison.Ordinal),
            ("StartsWith", [string s, StringComparison how]) => text.StartsWith(s, how),
            ("StartsWith", [char c]) => text.StartsWith(c),
            ("EndsWith", [string s]) => text.EndsWith(s, StringComparison.Ordinal),
            ("EndsWith", [string s, StringComparison how]) => text.EndsWith(s, how),
            ("EndsWith", [char c]) => text.EndsWith(c),
            ("Contains", [string s]) => text.Contains(s, StringComparison.Ordinal),
            ("Contains", [string s, StringComparison how]) => text.Contains(s, how),
            ("Contains", [char c]) => text.Contains(c),
            ("Equals", [null] or [null, StringComparison]) => false,
            ("Equals", [string s]) => text == s,
            ("Equals", [string s, StringComparison how]) => text.Equals(s, how),
            ("IndexOf", [string s]) => text.IndexOf(s, StringComparison.Ordinal),
            ("IndexOf", [string s, StringComparison how]) => text.IndexOf(s, how),
            ("IndexOf", [char c]) => text.IndexOf(c),
            ("Trim", []) => text.Trim(),
            ("ToUpper" or "ToUpperInvariant", []) => text.ToUpperInvariant(),
            ("ToLower" or "ToLowerInvariant", []) => text.ToLowerInvariant(),
            _ => throw new InvalidOperationException($"{method}({string.Join(", ", arguments.Select(a => a is null ? "null" : a.GetType().Name))}) is not a method DrHook works out for a text. It works out: {TextMethods}"),
        };
    }

    private static Expression BuildBinary(BinaryExpressionSyntax bin, TranslationContext tc)
    {
        SyntaxKind kind = bin.Kind();
        // Short-circuit logical operators stay bool-typed end-to-end.
        if (kind == SyntaxKind.LogicalAndExpression || kind == SyntaxKind.LogicalOrExpression)
        {
            Expression bl = AsBool(bin.Left, tc);
            Expression br = AsBool(bin.Right, tc);
            return kind == SyntaxKind.LogicalAndExpression
                ? Expression.AndAlso(bl, br)
                : Expression.OrElse(bl, br);
        }

        ExpressionType op = MapBinaryKind(kind);
        if (NamedIn(bin.Right, tc) is { } onTheRight) return WithAName(op, bin.Left, onTheRight, nameIsLeft: false, bin, tc);
        if (NamedIn(bin.Left, tc) is { } onTheLeft) return WithAName(op, bin.Right, onTheLeft, nameIsLeft: true, bin, tc);
        Expression left  = Build(bin.Left, tc);
        Expression right = Build(bin.Right, tc);
        if (left.Type != typeof(object) && right.Type != typeof(object)) return OfKnownTypes(op, left, right);
        // A member's type is known only at the hit, and so is what the operator means.
        return AtTheHit(op, left, right, bin);
    }

    // DayOfWeek.Friday, or System.DayOfWeek.Friday: a member of something that is no variable of the frame. It can be an enum's, whose type the
    // other operand has; and `ex` is no variable either.
    private static (string Of, string Member)? NamedIn(ExpressionSyntax node, TranslationContext tc)
    {
        if (node is not MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } access) return null;
        ExpressionSyntax first = access.Expression;
        while (first is MemberAccessExpressionSyntax { RawKind: (int)SyntaxKind.SimpleMemberAccessExpression } within) first = within.Expression;
        return first is IdentifierNameSyntax id && !tc.Schema.HasVariable(id.Identifier.Text) ? (access.Expression.ToString(), access.Name.Identifier.Text) : null;
    }

    private static Expression WithAName(ExpressionType op, ExpressionSyntax other, (string Of, string Member) name, bool nameIsLeft, BinaryExpressionSyntax bin, TranslationContext tc)
    {
        ParameterExpression value = Expression.Variable(typeof(object));
        Expression named = Expression.Call(NamedForMethod, value, Expression.Constant(other.ToString()), Expression.Constant(name.Of), Expression.Constant(name.Member), Expression.Constant(tc.Resolver));
        return Expression.Block([value], Expression.Assign(value, Coerce(Build(other, tc), typeof(object))),
            nameIsLeft ? AtTheHit(op, named, value, bin) : AtTheHit(op, value, named, bin));
    }

    private static Expression AtTheHit(ExpressionType op, Expression left, Expression right, BinaryExpressionSyntax bin)
    {
        Expression atTheHit = Expression.Call(OfTheHitsTypesMethod, Expression.Constant(op),
            Coerce(left, typeof(object)), Expression.Constant(bin.Left.ToString()), Coerce(right, typeof(object)), Expression.Constant(bin.Right.ToString()));
        return op is ExpressionType.Add or ExpressionType.Subtract or ExpressionType.Multiply or ExpressionType.Divide or ExpressionType.Modulo
            ? atTheHit : Expression.Convert(atTheHit, typeof(bool));
    }

    private static Expression OfKnownTypes(ExpressionType op, Expression left, Expression right)
    {
        if (left.Type != right.Type)
        {
            // Widen to a common numeric type via standard C# promotion (double > float > long > int).
            Type common = WidenedNumericType(left.Type, right.Type);
            (left, right) = (Coerce(left, common), Coerce(right, common));
        }
        return Expression.MakeBinary(op, left, right);
    }

    private static object? OfTheHitsTypes(ExpressionType op, object? left, string leftWritten, object? right, string rightWritten)
    {
        // An enum is its number, and compared with another enum it has to be of the same type.
        if (left is EnumAtTheStop one && right is EnumAtTheStop two && one.TypeName != two.TypeName)
            throw new InvalidOperationException($"'{leftWritten}' is a {one.TypeName} and '{rightWritten}' a {two.TypeName}, which cannot be compared or combined");
        (left, right) = ((left as EnumAtTheStop)?.Number ?? left, (right as EnumAtTheStop)?.Number ?? right);
        // As C# lifts it: a T? without a value equals null and nothing else, is neither less nor greater, and any sum with it has none.
        if (left is NoValue || right is NoValue)
        {
            bool equal = left is null or NoValue && right is null or NoValue;
            return op switch
            {
                ExpressionType.Equal => equal,
                ExpressionType.NotEqual => !equal,
                ExpressionType.LessThan or ExpressionType.LessThanOrEqual or ExpressionType.GreaterThan or ExpressionType.GreaterThanOrEqual => false,
                _ => new NoValue(null),
            };
        }
        // Whether a reference is null can be asked of every object and text; of two objects no more is known.
        if ((left is null || right is null) && (left ?? right) is null or string or ObjectAtTheStop && op is ExpressionType.Equal or ExpressionType.NotEqual)
            return (left is null && right is null) == (op == ExpressionType.Equal);
        if (left is not null and not ObjectAtTheStop && right is not null and not ObjectAtTheStop && (left.GetType() == right.GetType() || (IsNumber(left) && IsNumber(right))))
            return Expression.Lambda<Func<object>>(Coerce(OfKnownTypes(op, Expression.Constant(left), Expression.Constant(right)), typeof(object))).Compile(preferInterpretation: true)();

        (object? odd, string written, object? other) = left is null or ObjectAtTheStop || IsNumber(right) ? (left, leftWritten, right) : (right, rightWritten, left);
        throw new InvalidOperationException($"'{written}' is {Described(odd)}, which cannot be compared or combined with {(other is null or ObjectAtTheStop ? Described(other) : $"a value of type {other.GetType().Name}")}");
    }

    private static bool IsNumber(object? value) => value is sbyte or byte or short or ushort or int or uint or long or ulong or float or double or char or decimal or Half or Int128 or UInt128;

    private static string Described(object? value) => value switch { null => "null", ObjectAtTheStop o => $"an object ({o})", _ => $"a {value.GetType().Name}" };

    private static Type WidenedNumericType(Type a, Type b)
    {
        if (a == typeof(decimal) || b == typeof(decimal)) return typeof(decimal);
        if (a == typeof(double) || b == typeof(double)) return typeof(double);
        if (a == typeof(float)  || b == typeof(float))  return typeof(float);
        if (a == typeof(Half)   || b == typeof(Half))   return typeof(double);
        if (a == typeof(UInt128) || b == typeof(UInt128)) return typeof(UInt128);
        if (a == typeof(Int128) || b == typeof(Int128)) return typeof(Int128);
        if (a == typeof(ulong)  || b == typeof(ulong))  return typeof(ulong);
        if (a == typeof(long)   || b == typeof(long))   return typeof(long);
        if (a == typeof(uint)   || b == typeof(uint))   return typeof(uint);
        return typeof(int);
    }

    private static ExpressionType MapBinaryKind(SyntaxKind kind) => kind switch
    {
        SyntaxKind.AddExpression                => ExpressionType.Add,
        SyntaxKind.SubtractExpression           => ExpressionType.Subtract,
        SyntaxKind.MultiplyExpression           => ExpressionType.Multiply,
        SyntaxKind.DivideExpression             => ExpressionType.Divide,
        SyntaxKind.ModuloExpression             => ExpressionType.Modulo,
        SyntaxKind.EqualsExpression             => ExpressionType.Equal,
        SyntaxKind.NotEqualsExpression          => ExpressionType.NotEqual,
        SyntaxKind.LessThanExpression           => ExpressionType.LessThan,
        SyntaxKind.LessThanOrEqualExpression    => ExpressionType.LessThanOrEqual,
        SyntaxKind.GreaterThanExpression        => ExpressionType.GreaterThan,
        SyntaxKind.GreaterThanOrEqualExpression => ExpressionType.GreaterThanOrEqual,
        _ => throw new NotSupportedException($"unsupported operator: {kind}")
    };

    private static Expression Coerce(Expression e, Type target)
    {
        if (e.Type == target) return e;
        if (target == typeof(decimal) && (e.Type == typeof(double) || e.Type == typeof(float)))
            return Expression.Call(AsWrittenMethod, Expression.Convert(e, typeof(object)));
        // object → T unboxes; T → object boxes; numeric → numeric converts. Expression.Convert
        // handles all three uniformly via the runtime conversion logic the IL emitter produces.
        return Expression.Convert(e, target);
    }

    private static readonly MethodInfo AsWrittenMethod =
        typeof(CSharpCondition).GetMethod(nameof(AsWritten), BindingFlags.Static | BindingFlags.NonPublic)!;

    // 99.95 is compared with a decimal as 99.95. The runtime's own conversion gives that on .NET 10 and 99.95000000000000284217094304 on .NET 11.
    private static decimal AsWritten(object number) => decimal.Parse(Convert.ToString(number, CultureInfo.InvariantCulture)!, NumberStyles.Float, CultureInfo.InvariantCulture);

    // ─── Runtime helpers (called via Expression.Call from the compiled delegate) ──────────────

    private static readonly MethodInfo ReadIdentifierRawMethod =
        typeof(CSharpCondition).GetMethod(nameof(ReadIdentifierRaw), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo OfTheHitsTypesMethod =
        typeof(CSharpCondition).GetMethod(nameof(OfTheHitsTypes), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static readonly MethodInfo ResolveMemberMethod =
        typeof(CSharpCondition).GetMethod(nameof(ResolveMember), BindingFlags.Static | BindingFlags.NonPublic)!;

    private static object? ReadIdentifierRaw(IEvalContext ctx, string name)
    {
        // Locals are the inner scope: a local shadows a same-named argument.
        foreach (LocalValue l in ctx.Locals)
            if (l.Name == name)
                return l.IsAvailable ? ValueOf($"local '{name}'", l.ElementType, l.RawValue, l.StringValue, l.HasChildren, l.TypeName, l.EnumMember, l.EnumMembers) : throw NotAvailable($"local '{name}'");
        foreach (ArgumentValue a in ctx.Arguments)
            if (a.Name == name)
                return a.IsAvailable ? ValueOf($"argument '{name}'", a.ElementType, a.RawValue, a.StringValue, a.HasChildren, a.TypeName, a.EnumMember, a.EnumMembers) : throw NotAvailable($"argument '{name}'");
        throw new InvalidOperationException($"identifier '{name}' not found at this stop (no local or argument)");
    }

    private static InvalidOperationException NotAvailable(string what) => new($"{what} is not available at this stop, as in optimized code that no longer keeps it");

    /// <summary>An object at the stop, in an expression: not null, and known by its type's name only.</summary>
    private sealed record ObjectAtTheStop(string TypeName)
    {
        public override string ToString() => TypeName;
    }

    /// <summary>A <c>T?</c> without a value, in an expression.</summary>
    private sealed class NoValue(string? typeName)
    {
        public string? TypeName => typeName;
        public override string ToString() => "null";
    }

    /// <summary>An enum's value, in an expression.</summary>
    private sealed record EnumAtTheStop(object Number, string TypeName, string? Member, IReadOnlyList<(string Name, object Number)> Members)
    {
        public override string ToString() => ValueText.Of(Number, Member);
    }

    private static string WithoutNullable(string typeName) => typeName.StartsWith("System.Nullable<", StringComparison.Ordinal) ? typeName[16..^1] : typeName;

    private static readonly MethodInfo NamedForMethod =
        typeof(CSharpCondition).GetMethod(nameof(NamedFor), BindingFlags.Static | BindingFlags.NonPublic)!;

    // `of.member` as the operand beside `other`: the member of its enum type, when `of` is that type's name, or else what the resolver has.
    private static object? NamedFor(object? other, string otherWritten, string of, string member, IMemberResolver resolver)
    {
        string? type = other is EnumAtTheStop value ? value.TypeName : other is NoValue { TypeName: { } nullable } ? WithoutNullable(nullable) : null;
        // The runtime's name of a nested type lacks the type it is in, and the program may leave out the namespace.
        if (type is not null && (type == of || type.EndsWith("." + of, StringComparison.Ordinal) || of.EndsWith("." + type, StringComparison.Ordinal)))
        {
            if (other is not EnumAtTheStop { Members: var members }) return of; // beside a T? without a value: something, which is all that is asked
            foreach ((string name, object number) in members)
                if (name == member) return new EnumAtTheStop(number, type, name, members);
            throw new InvalidOperationException($"{type} has no member '{member}'. It has: {string.Join(", ", members.Take(20).Select(m => m.Name))}{(members.Count > 20 ? ", …" : "")}");
        }
        string variable = of.Split('.')[0], chain = $"{of}.{member}"[(variable.Length + 1)..];
        EvalStatus status = resolver.TryEvalMemberCall(variable, chain, TimeSpan.FromSeconds(10), out ArgumentValue v);
        if (status != EvalStatus.SetupFailed || v.Name is { Length: > 0 }) return MemberAt(status, v, variable, chain);
        throw new InvalidOperationException($"'{of}' is no variable at this stop{(type is null ? $", and '{otherWritten}' is no enum's value, of whose type it could be the name" : $", and '{otherWritten}' is a {type}, not a {of}")}");
    }

    private static object? ValueOf(string what, int elementType, object? rawValue, string? text, bool hasChildren, string? typeName, string? enumMember = null, IReadOnlyList<(string Name, object Number)>? enumMembers = null)
    {
        if (rawValue is not null && enumMembers is not null) return new EnumAtTheStop(rawValue, WithoutNullable(typeName!), enumMember, enumMembers);
        if ((rawValue ?? text) is { } value) return value;
        if (elementType == 0x11 && !hasChildren) return new NoValue(typeName); // a struct has children, and a T? without a value none
        // STRING, BYREF, CLASS, ARRAY, GENERICINST, OBJECT, SZARRAY: a reference. A null one has no type's name and no children.
        if (elementType is 0x0E or 0x10 or 0x12 or 0x14 or 0x15 or 0x1C or 0x1D)
            return typeName is null && !hasChildren ? null : new ObjectAtTheStop(typeName ?? "object");
        throw new InvalidOperationException($"{what} has no primitive value{(typeName is null ? "" : $": it is a {typeName}")}");
    }

    private static object? ResolveMember(IMemberResolver resolver, string thisLocalName, string memberName)
    {
        EvalStatus status = resolver.TryEvalMemberCall(thisLocalName, memberName, TimeSpan.FromSeconds(10), out ArgumentValue v);
        return MemberAt(status, v, thisLocalName, memberName);
    }

    private static object? MemberAt(EvalStatus status, ArgumentValue v, string of, string members)
    {
        string written = members.StartsWith('?') ? of + members : $"{of}.{members}";
        if (status == EvalStatus.Completed) return ValueOf($"member '{written}'", v.ElementType, v.RawValue, v.StringValue, v.HasChildren, v.TypeName, v.EnumMember, v.EnumMembers);
        if (v.Name is not { Length: > 0 } reached) throw new InvalidOperationException($"member eval '{written}' did not complete: {status}");
        string next = written.Length > reached.Length ? written[reached.Length..].TrimStart('?', '.').Split('.', '?')[0] : "";
        throw new InvalidOperationException(status switch
        {
            EvalStatus.NullOnTheWay => $"'{reached}' is null, so it has no '{next}'. With ?. it is asked only of one that is not: {reached}?.{next}",
            EvalStatus.ThrewException => $"'{reached}' threw {v.TypeName ?? "an exception"}",
            _ => $"'{reached}' has no '{next}' that can be read",
        });
    }

    // ─── Diagnostics passthrough + template brace pre-validation ──────────────────────────────

    private static void ThrowOnDiagnostics(ExpressionSyntax tree, string contextLabel)
    {
        foreach (var d in tree.GetDiagnostics())
            if (d.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error)
                throw new FormatException($"Roslyn parse error in {contextLabel}: {d.GetMessage()}");
    }

    private static void ValidateBraceStructure(string template)
    {
        int i = 0;
        while (i < template.Length)
        {
            char c = template[i];
            if (c == '{')
            {
                if (i + 1 < template.Length && template[i + 1] == '{') { i += 2; continue; }
                int close = template.IndexOf('}', i + 1);
                if (close < 0)
                    throw new FormatException($"unmatched '{{' at position {i} in template: \"{template}\"");
                if (close == i + 1)
                    throw new FormatException($"empty '{{}}' fragment at position {i} in template: \"{template}\"");
                i = close + 1;
                continue;
            }
            if (c == '}')
            {
                if (i + 1 < template.Length && template[i + 1] == '}') { i += 2; continue; }
                throw new FormatException($"unmatched '}}' at position {i} in template: \"{template}\"");
            }
            i++;
        }
    }
}
