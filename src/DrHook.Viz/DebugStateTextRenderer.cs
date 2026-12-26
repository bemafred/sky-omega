using SkyOmega.DrHook.Wire;

namespace SkyOmega.DrHook.Viz;

/// <summary>The ONE projection of a debug-state <see cref="WireSnapshot"/> / <see cref="WireDelta"/> to readable
/// text — a compact block per snapshot, one line per delta. Both the live console view (<c>ConsoleDebugStateView</c>,
/// which tails the stream) and the on-demand image tool (<c>drhook_snapshot_image</c>, which rasterizes this text
/// to a PNG) render through THIS, so the two never fork: the image is a photograph of exactly what a text view
/// shows. Writes to an injected <see cref="TextWriter"/> (a <c>StringWriter</c> for the image path, the console for
/// the live view).</summary>
public static class DebugStateTextRenderer
{
    /// <summary>Render one self-contained snapshot as a block. <paramref name="seq"/> is the snapshot's sequence
    /// number for the header; <paramref name="source"/> reads the source-on-step window from disk (best-effort —
    /// the transport is a local UDS, so a view is co-located with the source tree).</summary>
    public static void RenderSnapshot(TextWriter o, WireSnapshot s, long seq, SourceWindowReader source)
    {
        o.WriteLine();
        o.WriteLine($"── snapshot #{seq} @ {s.CapturedAt} ──");
        o.WriteLine($"  session : pid={s.Session.Pid} {(s.Session.Owned ? "owned" : "borrowed")} runtime=.NET{s.Session.RuntimeMajor?.ToString() ?? "?"} exec={s.Session.Execution}");

        if (s.Position.Stop is { } stop)
        {
            o.WriteLine($"  stop    : {stop}{(s.Position.ExceptionType is { } et ? $" [{et}]" : "")}");
            if (s.Position.CallStack.Length > 0) o.WriteLine($"  frame   : {s.Position.CallStack[0].Display}");
            if (s.Position.CallStack.Length > 1)
                foreach (WireFrame f in s.Position.CallStack) o.WriteLine($"      {f.Display}");

            // source-on-step (ADR-012 Phase 4): the structured top-frame File+Line lets us read the actual source
            // from disk and show a window with the stopped line marked. Best-effort — a missing / oversized /
            // drifted file shows a short note instead of source, never an error.
            if (s.Position.CallStack.Length > 0)
            {
                WireFrame top = s.Position.CallStack[0];
                SourceWindow window = source.Read(top);
                if (window.HasSource)
                {
                    o.WriteLine($"  source  : {Path.GetFileName(window.FilePath)}");
                    foreach (SourceLine line in window.Lines)
                        o.WriteLine($"  {(line.IsCurrent ? "►" : " ")} {line.Number,4}  {line.Text}");
                }
                else if (top.File is not null)
                {
                    string why = window.Status switch
                    {
                        SourceWindowStatus.FileNotFound => "not found on disk",
                        SourceWindowStatus.FileTooLarge => "too large to show",
                        SourceWindowStatus.LineOutOfRange => "source out of date",
                        _ => "unavailable",
                    };
                    o.WriteLine($"  source  : {Path.GetFileName(top.File)} ({why})");
                }
            }

            if (s.Position.Locals.Length > 0)
                o.WriteLine($"  locals  : {string.Join(", ", s.Position.Locals.Select(FormatVar))}");
            if (s.Position.Arguments.Length > 0)
                o.WriteLine($"  args    : {string.Join(", ", s.Position.Arguments.Select(FormatVar))}");
        }
        else
        {
            o.WriteLine($"  ({FormatEnd(s.Session) ?? "running — no synchronized frame"})");
        }

        foreach (WireBreakpoint b in s.Breakpoints)
            o.WriteLine($"  break   : {FormatBreakpoint(b)}");

        WireStreams st = s.Streams;
        o.WriteLine($"  streams : console={st.Console}(+{st.ConsoleDropped}) logs={st.Logs}(+{st.LogsDropped}) anomalies={st.Anomalies}(+{st.AnomaliesDropped})");
    }

    /// <summary>Render one live delta as a single line (lifecycle event / log / anomaly / hypothesis). A console
    /// delta is what one read of the target's pipe returned, so it can hold several lines and usually ends with
    /// its last line's newline: it is rendered as one line per line of output, each led by the stream. The part
    /// after the last newline, when there is one, is a line too; the delta that continues it starts a new one.</summary>
    public static void RenderDelta(TextWriter o, WireDelta d)
    {
        if (d.Kind != "console")
        {
            o.WriteLine($"  Δ {d.Kind,-10} {FormatDeltaDetail(d)}");
            return;
        }
        string[] lines = (d.ConsoleText ?? "").Replace("\r\n", "\n").Split('\n');
        int count = lines.Length > 1 && lines[^1].Length == 0 ? lines.Length - 1 : lines.Length; // no line after a final newline
        for (int i = 0; i < count; i++)
            o.WriteLine($"  Δ {d.Kind,-10} [{d.ConsoleStream}] {lines[i]}");
    }

    // ── Per-item formatters — SHARED by every text projection (this block/line renderer, the image tool through it,
    //    and the TUI dashboard's panes), so a value, delta or breakpoint reads the same on every surface. ──

    /// <summary>What a view says of a target that has no position because the session's target is gone, or null
    /// while the target runs or is stopped: "target exited with code 3" or "target was killed by signal 11
    /// (SIGSEGV)" when the snapshot says how it ended, "target exited" when it does not, "debugger lost" after
    /// mscordbi's DebuggerError or an exit it never delivered.</summary>
    public static string? FormatEnd(WireSession s) => s.Execution switch
    {
        "Exited" => $"target {s.Exit ?? "exited"}",
        "DebuggerLost" => "debugger lost",
        _ => null,
    };

    /// <summary>A delta's payload as text, without the kind prefix: the event name, the log message (FAULT-tagged),
    /// "Kind: observed" for an anomaly, "[stream] text" for console output, "▸ lens: text" for a hypothesis.</summary>
    public static string FormatDeltaDetail(WireDelta d) => d.Kind switch
    {
        "event"   => d.Event ?? "",
        "log"     => $"{(d.LogFault == true ? "FAULT " : "")}{d.LogMessage}",
        "anomaly" => $"{d.AnomalyKind}: {d.AnomalyObserved}",
        "console" => $"[{d.ConsoleStream}] {d.ConsoleText}",
        "hypothesis" => $"▸ {(d.HypothesisLens ?? "").ToLowerInvariant()}: {d.HypothesisText}",
        _         => "",
    };

    /// <summary>A breakpoint as "id=N kind location hits=H" — the location is file-name:line for a line breakpoint (the
    /// file NAME, like a stack frame's display — the full path carried on the wire would crowd out the line number and
    /// hit count in any pane), else Type.Method.</summary>
    public static string FormatBreakpoint(WireBreakpoint b)
        => $"id={b.Id} {b.Kind} {(b.Kind is "line" or "pending" ? $"{Path.GetFileName(b.File)}:{b.Line}" : (b.Type is null ? b.Method : $"{b.Type}.{b.Method}"))} hits={b.HitCount}";

    /// <summary>A local/argument as "name=value": the rendered value when present (a primitive or string); else the
    /// runtime type for a non-null object (so `this` reads as `{Worker}`, not a bare "?"); else an expandable marker
    /// "{…}" for an object whose type didn't resolve; else "null" for a null / unavailable value.</summary>
    public static string FormatVar(WireVar v)
        => $"{v.Name}={v.Value ?? (v.TypeName is { } t && (v.HasChildren || v.ElementType != 0x11) ? $"{{{ShortType(t)}}}" : v.HasChildren ? "{…}" : v.ElementType == 0 ? "(not available)" : "null")}";

    // Abbreviate a (possibly generic) full type name for display: reduce each qualified name component to its
    // simple name (namespace dropped, generic-arity backtick dropped) while preserving the generic structure
    // (<, >, commas, []). "System.Collections.Generic.List<System.Int32>" → "List<Int32>".
    private static string ShortType(string typeName)
    {
        var sb = new System.Text.StringBuilder(typeName.Length);
        int i = 0;
        while (i < typeName.Length)
        {
            char c = typeName[i];
            if (char.IsLetterOrDigit(c) || c is '_' or '.' or '`')
            {
                int start = i;
                while (i < typeName.Length && (char.IsLetterOrDigit(typeName[i]) || typeName[i] is '_' or '.' or '`')) i++;
                sb.Append(SimpleName(typeName.AsSpan(start, i - start)));
            }
            else { sb.Append(c); i++; }
        }
        return sb.ToString();
    }

    // One qualified component → its simple name: drop the namespace (after the last '.') and the arity backtick.
    private static string SimpleName(ReadOnlySpan<char> qualified)
    {
        int dot = qualified.LastIndexOf('.');
        ReadOnlySpan<char> simple = dot >= 0 ? qualified[(dot + 1)..] : qualified;
        int tick = simple.IndexOf('`');
        return (tick >= 0 ? simple[..tick] : simple).ToString();
    }
}
