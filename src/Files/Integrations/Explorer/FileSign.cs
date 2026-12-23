using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;

namespace Files.Explorer;

/// <summary>
/// Who made a file or folder of an own place and who changed it last (decision 120): an extended attribute of the file itself, so it goes along with a rename, a move and the way through the recycle bin, and nothing has to be kept in step with it.
/// <see cref="ChangedBy"/> counts only while the file still has the time it was signed with: what is changed from outside the app has no name. A disk that takes no such attributes has files without names, nothing else.
/// </summary>
public sealed partial record FileSign(DateTimeOffset Made, Guid? MadeBy, long ChangedTicks, Guid? ChangedBy)
{
    private const string Name = "user.files.by";

    public static FileSign? Read(string path)
    {
        if (!OperatingSystem.IsLinux()) return null;
        var buffer = new byte[160];
        var n = GetAttribute(path, Name, buffer, buffer.Length);
        return n > 0 ? Parse(Encoding.ASCII.GetString(buffer, 0, (int)n)) : null;
    }

    /// <summary>Writes it on the entry itself, never on what a link points to; false when the disk does not take it.</summary>
    public bool Write(string path)
    {
        if (!OperatingSystem.IsLinux()) return false;
        var value = Encoding.ASCII.GetBytes(ToText());
        return SetAttribute(path, Name, value, value.Length, 0) == 0;
    }

    public string ToText() => string.Join('|', "1", Made.ToUnixTimeMilliseconds().ToString(CultureInfo.InvariantCulture), MadeBy?.ToString("N") ?? "", ChangedTicks.ToString(CultureInfo.InvariantCulture), ChangedBy?.ToString("N") ?? "");

    public static FileSign? Parse(string text)
    {
        var p = text.Split('|');
        return p.Length == 5 && p[0] == "1" && long.TryParse(p[1], NumberStyles.None, CultureInfo.InvariantCulture, out var made) && made < 253_402_300_799_999 && long.TryParse(p[3], NumberStyles.None, CultureInfo.InvariantCulture, out var ticks)
            ? new FileSign(DateTimeOffset.FromUnixTimeMilliseconds(made), Guid.TryParseExact(p[2], "N", out var by) ? by : null, ticks, Guid.TryParseExact(p[4], "N", out var last) ? last : null) : null;
    }

    [LibraryImport("libc", EntryPoint = "lgetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetAttribute(string path, string name, byte[] value, nint size);

    [LibraryImport("libc", EntryPoint = "lsetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetAttribute(string path, string name, byte[] value, nint size, int flags);
}
