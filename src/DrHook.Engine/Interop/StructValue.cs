// The value of a struct that is one value to its reader: a decimal, a date, a Guid, an enum's number. Read from the struct's bytes or its
// fields, without running code in the target (finding 160). A struct not known here has no value of its own, and shows its fields.
//
// PRECONDITION: process synchronized.

using System.Runtime.InteropServices;

namespace SkyOmega.DrHook.Engine.Interop;

internal static unsafe class StructValue
{
    private static readonly Guid IID_ICorDebugGenericValue = new("CC7BCAF8-8A68-11D2-983C-0000F808342D");
    private const int ValueGetSize = 4;         // ICorDebugValue
    private const int GenericValueGetValue = 7; // ICorDebugGenericValue
    private const int LargestRead = 16;         // the largest of the types below

    private static nint Slot(nint pUnk, int index) => ((nint*)*(nint*)pUnk)[index];

    /// <summary>The struct's value as the CLR type of the same name, or null for a type not known here and for bits that are no value of it.
    /// <paramref name="typeName"/> is the runtime's name of it.</summary>
    public static object? Read(nint pValue, string? typeName)
    {
        try
        {
            return typeName switch
            {
                "System.Decimal" => Bits<decimal>(pValue) is { } bits ? new decimal(decimal.GetBits(bits)) : null, // the constructor checks the bits
                "System.DateTime" => Bits<ulong>(pValue) is { } bits && (long)(bits & 0x3FFF_FFFF_FFFF_FFFF) <= DateTime.MaxValue.Ticks ? MemoryMarshal.Cast<ulong, DateTime>([bits])[0] : null,
                "System.DateTimeOffset" => ReadDateTimeOffset(pValue),
                "System.TimeSpan" => Bits<long>(pValue) is { } ticks ? new TimeSpan(ticks) : null,
                "System.DateOnly" => Bits<int>(pValue) is { } day ? DateOnly.FromDayNumber(day) : null,
                "System.TimeOnly" => Bits<long>(pValue) is { } ticks ? new TimeOnly(ticks) : null,
                "System.Guid" => Bits<Guid>(pValue),
                "System.Half" => Bits<Half>(pValue),
                "System.Int128" => Bits<Int128>(pValue),
                "System.UInt128" => Bits<UInt128>(pValue),
                // A boxed primitive: its value is a struct of this name.
                "System.Boolean" => Bits<byte>(pValue) is { } b ? b != 0 : null,
                "System.Char" => Bits<char>(pValue),
                "System.SByte" => Bits<sbyte>(pValue),
                "System.Byte" => Bits<byte>(pValue),
                "System.Int16" => Bits<short>(pValue),
                "System.UInt16" => Bits<ushort>(pValue),
                "System.Int32" => Bits<int>(pValue),
                "System.UInt32" => Bits<uint>(pValue),
                "System.Int64" => Bits<long>(pValue),
                "System.UInt64" => Bits<ulong>(pValue),
                "System.Single" => Bits<float>(pValue),
                "System.Double" => Bits<double>(pValue),
                "System.IntPtr" => Bits<nint>(pValue),
                "System.UIntPtr" => Bits<nuint>(pValue),
                _ => null,
            };
        }
        catch (ArgumentException) { return null; } // bits that are no value of the type: a local not assigned yet, or overwritten memory
    }

    // The instant and its offset. By their names: the runtime chooses this struct's layout.
    private static object? ReadDateTimeOffset(nint pValue)
    {
        if (Field(pValue, "_dateTime") is not DateTime utc) return null;
        int minutes = Field(pValue, "_offsetMinutes") switch { int m => m, short m => m, _ => int.MinValue };
        if (minutes == int.MinValue) return null;
        TimeSpan offset = TimeSpan.FromMinutes(minutes);
        return new DateTimeOffset(DateTime.SpecifyKind(utc + offset, DateTimeKind.Unspecified), offset);
    }

    /// <summary>The value of the struct's field of this name, or null when it has none.</summary>
    internal static object? Field(nint pValue, string name)
    {
        nint field = FieldEnumerator.GetFieldValueByName(pValue, name);
        if (field == 0) return null;
        try { return Variables.ReadValue(field).RawValue; }
        finally { RuntimeNavigation.Release(field); }
    }

    // GetValue copies the whole value, so its size is checked against the type's before (ADR-014).
    private static T? Bits<T>(nint pValue) where T : unmanaged
    {
        uint size;
        if (((delegate* unmanaged[Cdecl]<nint, uint*, int>)Slot(pValue, ValueGetSize))(pValue, &size) < 0 || size != sizeof(T) || size > LargestRead) return null;
        Guid iid = IID_ICorDebugGenericValue;
        nint generic;
        if (((delegate* unmanaged[Cdecl]<nint, Guid*, nint*, int>)Slot(pValue, 0))(pValue, &iid, &generic) < 0) return null;
        try
        {
            T value = default;
            return ((delegate* unmanaged[Cdecl]<nint, void*, int>)Slot(generic, GenericValueGetValue))(generic, &value) < 0 ? null : value;
        }
        finally { RuntimeNavigation.Release(generic); }
    }
}
