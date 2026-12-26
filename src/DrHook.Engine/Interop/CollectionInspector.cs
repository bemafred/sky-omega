// The elements of a List<T>, a Dictionary<TKey, TValue> and a HashSet<T>, read from their fields without running code in the target
// (finding 162). Their fields, the same on .NET 10 and .NET 11, are the runtime's own and could change: ValuesShownTest runs on both.
// Any other collection shows its fields.
//
// A child is named as C# reaches it: [3] in a list, ["tea"] or [5] by a dictionary's key. An entry whose key is no single value, and a set's
// element, has no such name: it goes by its place, [#0]. The fields stay reachable by their names, as _items.
//
// PRECONDITION: process synchronized.

using System.Globalization;

namespace SkyOmega.DrHook.Engine.Interop;

internal static class CollectionInspector
{
    private const int MaxShown = 64;            // as ArrayInspector
    internal const int MaxSearched = 10_000;    // entries looked through for a key: the runtime's hash code of it is not known here

    /// <summary>The number of elements, or null when the value is none of these collections.</summary>
    public static int? CountOf(nint pValue, string? typeName)
    {
        if (typeName is null || !typeName.StartsWith("System.Collections.Generic.", StringComparison.Ordinal)) return null;
        if (typeName.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal)) return StructValue.Field(pValue, "_size") as int?;
        if (typeName.StartsWith("System.Collections.Generic.Dictionary<", StringComparison.Ordinal) || typeName.StartsWith("System.Collections.Generic.HashSet<", StringComparison.Ordinal))
            return StructValue.Field(pValue, "_count") is int used && StructValue.Field(pValue, "_freeCount") is int free ? used - free : null;
        return null;
    }

    /// <summary>The elements, one level, or null when the value is none of these collections.</summary>
    public static IReadOnlyList<FieldValue>? Elements(nint pValue)
    {
        string? typeName = ValueTypeInspector.Read(pValue, 0x12).TypeName;
        if (CountOf(pValue, typeName) is not { } count) return null;
        var shown = new List<FieldValue>();
        Walk(pValue, typeName!, MaxShown, (name, element) =>
        {
            ArgumentValue v = element == 0 ? new ArgumentValue(0, null) : Variables.ReadValue(element);
            shown.Add(new FieldValue(name, v.ElementType, v.RawValue, v.StringValue, null, v.HasChildren, v.TypeName, v.EnumMember, v.Count));
            return false;
        });
        if (count > shown.Count) shown.Add(new FieldValue($"[…{(count - shown.Count).ToString(CultureInfo.InvariantCulture)} more]", 0, null));
        return shown;
    }

    /// <summary>The element that <see cref="Elements"/> names so, or would, as an OWNED value; 0 when there is none, or the value is none of
    /// these collections.</summary>
    public static nint ElementByName(nint pValue, string name)
    {
        string? typeName = ValueTypeInspector.Read(pValue, 0x12).TypeName;
        if (CountOf(pValue, typeName) is not { } count) return 0;
        if (typeName!.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal))
            return int.TryParse(name.AsSpan(1, name.Length - 2), NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index < count ? InArray(pValue, "_items", index) : 0;
        nint found = 0;
        Walk(pValue, typeName, MaxSearched, (own, element) =>
        {
            if (own != name) return false;
            found = element;
            return true;
        });
        return found;
    }

    // Each element with its name, until the visitor takes one: that one is the visitor's to release.
    private static void Walk(nint pValue, string typeName, int atMost, Func<string, nint, bool> takes)
    {
        bool list = typeName.StartsWith("System.Collections.Generic.List<", StringComparison.Ordinal);
        bool set = typeName.StartsWith("System.Collections.Generic.HashSet<", StringComparison.Ordinal);
        if (StructValue.Field(pValue, list ? "_size" : "_count") is not int slots) return;
        nint array = FieldEnumerator.GetFieldValueByName(pValue, list ? "_items" : "_entries");
        if (array == 0) return;
        try
        {
            for (int i = 0, seen = 0; i < slots && seen < atMost; i++)
            {
                nint slot = ArrayInspector.GetElementValueByIndex(array, [i]);
                nint element = slot;
                string name = $"[{i.ToString(CultureInfo.InvariantCulture)}]";
                if (!list && slot != 0)
                {
                    // A removed entry is kept in a chain of free ones, marked by a next below -1.
                    if (StructValue.Field(slot, set ? "Next" : "next") is not int next || next < -1) { RuntimeNavigation.Release(slot); continue; }
                    name = set ? $"[#{seen}]" : KeyName(slot) ?? $"[#{seen}]";
                    if (set || name[1] != '#')
                    {
                        element = FieldEnumerator.GetFieldValueByName(slot, set ? "Value" : "value");
                        RuntimeNavigation.Release(slot);
                    }
                }
                seen++;
                if (takes(name, element)) return;
                if (element != 0) RuntimeNavigation.Release(element);
            }
        }
        finally { RuntimeNavigation.Release(array); }
    }

    // Null for a key that is no single value: the entry is shown then, with its key and its value.
    private static string? KeyName(nint entry)
    {
        nint key = FieldEnumerator.GetFieldValueByName(entry, "key");
        if (key == 0) return null;
        try
        {
            ArgumentValue v = Variables.ReadValue(key);
            return v.StringValue is { } text ? $"[\"{text.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"]" : v.RawValue is { } raw ? $"[{ValueText.Of(raw, v.EnumMember)}]" : null;
        }
        finally { RuntimeNavigation.Release(key); }
    }

    private static nint InArray(nint pValue, string field, int index)
    {
        nint array = FieldEnumerator.GetFieldValueByName(pValue, field);
        if (array == 0) return 0;
        try { return ArrayInspector.GetElementValueByIndex(array, [index]); }
        finally { RuntimeNavigation.Release(array); }
    }
}
