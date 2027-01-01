using System.Runtime.InteropServices;

namespace IMChg.Common;

/// <summary>エクスプローラーと同じ、数字の大きさを考えた名前の順</summary>
public sealed partial class NaturalStringComparer : IComparer<string>
{
    public static NaturalStringComparer Shared { get; } = new();

    public int Compare(string? x, string? y) => StrCmpLogicalW(x ?? "", y ?? "");

    [LibraryImport("shlwapi.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int StrCmpLogicalW(string x, string y);
}
