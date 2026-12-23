using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Files.Documents;

/// <summary>
/// The text of a Word or Excel file (decision 123), read with nothing but the ZIP and XML readers of .NET: nothing is run, no address in the file is followed, no DTD is read. The table of contents of a ZIP may lie, so what is unpacked is counted while it is read
/// (<see cref="MaxUnpacked"/>), and a file with more parts, rows, columns or text than the limits is cut and says so. Throws <see cref="InvalidDataException"/> for a file that is none of these.
/// </summary>
public static class OfficeText
{
    /// <summary>The limits of the viewer (<c>ViewOffice.js</c>), and 2 million characters of text in all.</summary>
    public const int MaxParts = 5000, MaxRows = 5000, MaxColumns = 50, MaxCell = 2000, MaxText = 2_000_000, MaxShared = 1_000_000;
    public const long MaxUnpacked = 64L * 1024 * 1024;

    public static (string Text, bool Cut) Word(Stream file, CancellationToken ct)
    {
        using var zip = Open(file);
        long left = MaxUnpacked;
        var text = new StringBuilder();
        using var xml = Read(zip, "word/document.xml", ref left) ?? throw new InvalidDataException("no document");
        while (xml.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (text.Length > MaxText) return (text.ToString(0, MaxText), true);
            if (xml.NodeType == XmlNodeType.Element)
            {
                // the same content a second time, for old programs; and the marks of a change nobody accepted hold their text in delText, which is not read
                if (xml.LocalName == "Fallback") { Skip(xml); continue; }
                if (xml.LocalName == "t" && !xml.IsEmptyElement) text.Append(Inner(xml));
                else if (xml.LocalName == "tab") text.Append('\t');
                else if (xml.LocalName is "br" or "cr") text.Append('\n');
                if (xml is { LocalName: "p", IsEmptyElement: true }) text.Append('\n');
            }
            else if (xml.NodeType == XmlNodeType.EndElement)
            {
                if (xml.LocalName == "p") text.Append('\n');
                else if (xml.LocalName == "tc") { TrimEnd(text); text.Append('\t'); }          // a cell ends its last paragraph: the cells of a row stand on one line
                else if (xml.LocalName == "tr") { TrimEnd(text); text.Append('\n'); }
            }
        }
        return (text.ToString().Trim('\n', ' '), false);
    }

    public static (string Text, bool Cut) Excel(Stream file, CancellationToken ct)
    {
        using var zip = Open(file);
        long left = MaxUnpacked;
        var (sheets, from1904) = Sheets(zip, ref left);
        var shared = Shared(zip, ref left, ct);
        var dates = DateStyles(zip, ref left);
        var text = new StringBuilder();
        var cut = false;
        foreach (var (name, part) in sheets)
        {
            text.Append("# ").Append(name).Append('\n');
            using var xml = Read(zip, part, ref left);
            if (xml is null) continue;
            var rows = 0;
            while (xml.Read())
            {
                ct.ThrowIfCancellationRequested();
                if (xml is not { NodeType: XmlNodeType.Element, LocalName: "row", IsEmptyElement: false }) continue;
                if (++rows > MaxRows || text.Length > MaxText) { cut = true; break; }
                cut |= Row(xml, shared, dates, from1904, text);
            }
            text.Append('\n');
            if (text.Length > MaxText) break;
        }
        return (text.ToString().Trim('\n'), cut);
    }

    private static bool Row(XmlReader xml, List<string> shared, HashSet<int> dates, bool from1904, StringBuilder text)
    {
        var depth = xml.Depth;
        var (next, cut) = (0, false);
        var line = new StringBuilder();
        while (xml.Read() && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
        {
            if (xml is not { NodeType: XmlNodeType.Element, LocalName: "c" }) continue;
            var column = Column(xml.GetAttribute("r")) ?? next;
            var (type, style) = (xml.GetAttribute("t"), int.TryParse(xml.GetAttribute("s"), NumberStyles.None, CultureInfo.InvariantCulture, out var s) ? s : 0);
            var value = xml.IsEmptyElement ? "" : Cell(xml, type, dates.Contains(style), shared, from1904);
            if (value.Length == 0) continue;
            if (column >= MaxColumns) { cut = true; continue; }
            for (; next < column; next++) line.Append('\t');
            if (value.Length > MaxCell) { value = value[..MaxCell]; cut = true; }
            line.Append(value.Replace('\t', ' ').Replace('\n', ' ').Replace("\r", ""));
        }
        if (line.Length > 0) text.Append(line).Append('\n');
        return cut;
    }

    /// <summary>What a cell shows: a shared or own text, true or false, an error as it is, a date for a number with a date's format, else the number. Of a formula the value that was stored with it.</summary>
    private static string Cell(XmlReader xml, string? type, bool date, List<string> shared, bool from1904)
    {
        var depth = xml.Depth;
        var (value, own) = ("", new StringBuilder());
        while (xml.Read() && !(xml.NodeType == XmlNodeType.EndElement && xml.Depth == depth))
        {
            if (xml is not { NodeType: XmlNodeType.Element, IsEmptyElement: false }) continue;
            if (xml.LocalName == "v") value = Inner(xml);
            else if (xml.LocalName == "rPh") Skip(xml);
            else if (xml.LocalName == "t") own.Append(Inner(xml));
        }
        return type switch
        {
            "s" => int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var i) && i < shared.Count ? shared[i] : "",
            "inlineStr" => own.ToString(),
            "b" => value == "1" ? "TRUE" : "FALSE",
            "str" or "e" or "d" => value,
            _ => date && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var days) ? Date(days, from1904) ?? value : value,
        };
    }

    private static string? Date(double days, bool from1904)
    {
        if (days is < 0 or > 2_958_465) return null;
        if (days < 1) return DateTime.MinValue.AddSeconds(Math.Round(days * 86400)).ToString("HH:mm:ss", CultureInfo.InvariantCulture);
        // Excel counts a 29 February 1900 that never was: before it a day is one later
        var at = (from1904 ? new DateTime(1904, 1, 1) : new DateTime(1899, 12, days < 60 ? 31 : 30)).AddDays(Math.Floor(days)).AddSeconds(Math.Round((days - Math.Floor(days)) * 86400));
        return at.ToString(at.TimeOfDay == TimeSpan.Zero ? "yyyy-MM-dd" : "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
    }

    /// <summary>The number of a column from "BC12", counted from 0; null without letters.</summary>
    private static int? Column(string? cell)
    {
        var n = 0;
        foreach (var c in cell ?? "") { if (c is < 'A' or > 'Z') break; n = n * 26 + (c - 'A' + 1); if (n > 20_000) break; }
        return n == 0 ? null : n - 1;
    }

    private static (List<(string Name, string Part)> Sheets, bool From1904) Sheets(ZipArchive zip, ref long left)
    {
        var parts = new Dictionary<string, string>(StringComparer.Ordinal);
        using (var rels = Read(zip, "xl/_rels/workbook.xml.rels", ref left))
            while (rels?.Read() == true)
                if (rels is { NodeType: XmlNodeType.Element, LocalName: "Relationship" } && rels.GetAttribute("Id") is { } id && rels.GetAttribute("Target") is { } target && rels.GetAttribute("TargetMode") != "External")
                    parts[id] = target.StartsWith('/') ? target[1..] : "xl/" + target;
        var sheets = new List<(string, string)>();
        var from1904 = false;
        using var book = Read(zip, "xl/workbook.xml", ref left) ?? throw new InvalidDataException("no workbook");
        while (book.Read())
        {
            if (book.NodeType != XmlNodeType.Element) continue;
            if (book.LocalName == "workbookPr") from1904 = book.GetAttribute("date1904") is "1" or "true";
            if (book.LocalName != "sheet") continue;
            var (name, id) = (book.GetAttribute("name") ?? "", (string?)null);
            while (book.MoveToNextAttribute()) if (book is { LocalName: "id", Prefix.Length: > 0 }) id = book.Value;
            book.MoveToElement();
            if (id is not null && parts.TryGetValue(id, out var part) && sheets.Count < 200) sheets.Add((name, part));
        }
        return (sheets, from1904);
    }

    private static List<string> Shared(ZipArchive zip, ref long left, CancellationToken ct)
    {
        var all = new List<string>();
        using var xml = Read(zip, "xl/sharedStrings.xml", ref left);
        if (xml is null) return all;
        StringBuilder? one = null;
        while (xml.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (xml is { NodeType: XmlNodeType.Element, LocalName: "si" }) { if (all.Count >= MaxShared) break; if (xml.IsEmptyElement) all.Add(""); else one = new(); }
            else if (xml is { NodeType: XmlNodeType.EndElement, LocalName: "si" }) { all.Add(one?.ToString() ?? ""); one = null; }
            else if (xml is { NodeType: XmlNodeType.Element, LocalName: "rPh" }) Skip(xml);
            else if (xml is { NodeType: XmlNodeType.Element, LocalName: "t", IsEmptyElement: false }) one?.Append(Inner(xml));
        }
        return all;
    }

    /// <summary>The numbers of the cell formats that show a number as a date or a time.</summary>
    private static HashSet<int> DateStyles(ZipArchive zip, ref long left)
    {
        var (own, styles) = (new HashSet<int>(), new HashSet<int>());
        using var xml = Read(zip, "xl/styles.xml", ref left);
        if (xml is null) return styles;
        var (inside, index) = (false, 0);
        while (xml.Read())
        {
            if (xml.LocalName == "cellXfs") inside = xml.NodeType == XmlNodeType.Element && !xml.IsEmptyElement;
            if (xml.NodeType != XmlNodeType.Element || !(xml.LocalName is "numFmt" or "xf") || !int.TryParse(xml.GetAttribute("numFmtId"), NumberStyles.None, CultureInfo.InvariantCulture, out var id))
            {
                if (inside && xml is { NodeType: XmlNodeType.Element, LocalName: "xf" }) index++;
                continue;
            }
            if (xml.LocalName == "numFmt") { if (IsDate(xml.GetAttribute("formatCode") ?? "")) own.Add(id); }
            else if (inside) { if (id is >= 14 and <= 22 or >= 27 and <= 36 or >= 45 and <= 47 or >= 50 and <= 58 || own.Contains(id)) styles.Add(index); index++; }
        }
        return styles;
    }

    /// <summary>Whether a format shows a date or a time of day: a letter of one outside quotes, brackets and escapes. A length of time ("[h]:mm") is none and stays its number of days.</summary>
    public static bool IsDate(string format)
    {
        for (var i = 0; i < format.Length; i++)
        {
            var c = format[i];
            if (c is '\\' or '_' or '*') { i++; continue; }
            if (c is '"' or '[')
            {
                var end = format.IndexOf(c == '"' ? '"' : ']', i + 1);
                if (end < 0) return false;
                if (c == '[' && end > i + 1 && format[(i + 1)..end].All(x => x is 'h' or 'H' or 'm' or 'M' or 's' or 'S')) return false;
                i = end;
                continue;
            }
            if (c is 'd' or 'D' or 'm' or 'M' or 'y' or 'Y' or 'h' or 'H' or 's' or 'S') return true;
        }
        return false;
    }

    // ---- the ZIP and its XML ----

    private static ZipArchive Open(Stream file)
    {
        var zip = new ZipArchive(file, ZipArchiveMode.Read, leaveOpen: true);
        if (zip.Entries.Count <= MaxParts) return zip;
        zip.Dispose();
        throw new InvalidDataException("too many parts");
    }

    private static XmlReader? Read(ZipArchive zip, string part, ref long left)
    {
        if (zip.GetEntry(part) is not { } entry) return null;
        if (entry.Length > left) throw new InvalidDataException("too large unpacked");
        left -= entry.Length;
        return XmlReader.Create(new Counted(entry.Open(), entry.Length), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true, CloseInput = true });
    }

    /// <summary>The text of the element the reader stands on; it stands on its end afterwards.</summary>
    private static string Inner(XmlReader xml)
    {
        var (depth, text) = (xml.Depth, new StringBuilder());
        while (xml.Read() && xml.Depth > depth) if (xml.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace or XmlNodeType.Whitespace && text.Length <= MaxText) text.Append(xml.Value);
        return text.ToString();
    }

    private static void Skip(XmlReader xml)
    {
        if (xml.IsEmptyElement) return;
        var depth = xml.Depth;
        while (xml.Read() && xml.Depth > depth) { }
    }

    private static void TrimEnd(StringBuilder text) { while (text.Length > 0 && text[^1] is '\n' or '\t') text.Length--; }

    /// <summary>A part of the ZIP that may give no more bytes than its table of contents said.</summary>
    private sealed class Counted(Stream inner, long most) : Stream
    {
        private long _left = most;

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> buffer)
        {
            var n = inner.Read(buffer);
            return (_left -= n) < 0 ? throw new InvalidDataException("larger than it says") : n;
        }

        protected override void Dispose(bool disposing) { if (disposing) inner.Dispose(); base.Dispose(disposing); }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
