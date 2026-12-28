using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Files.Dav;

/// <summary>One resource of a multistatus answer. <see cref="Name"/> null: the root.</summary>
public sealed record DavResource(string Href, string Name, bool Folder, long Size, DateTimeOffset? Modified, DateTimeOffset? Made, IReadOnlyList<DavLock> Locks);

/// <summary>
/// The XML of the drive, with the runtime's reader and writer. A body is read with DTDs off (so no entity is ever expanded or fetched), at most <see cref="MaxBytes"/> and <see cref="MaxDepth"/> levels; every value is written by the writer, so a name is text and never markup.
/// </summary>
internal static class DavXml
{
    public const int MaxBytes = 64 * 1024, MaxDepth = 16;

    /// <summary>The names asked of a PROPFIND are written again for every entry of the answer, so their number and their length (with the namespaces) are bounded.</summary>
    public const int MaxAsked = 64, MaxAskedLength = 4096;

    public static readonly XNamespace Dav = "DAV:";

    private const string D = "DAV:";

    private static readonly string[] Properties = ["resourcetype", "displayname", "getcontentlength", "getlastmodified", "creationdate", "getetag", "supportedlock", "lockdiscovery"];

    /// <summary>The root element of a body; null when it is not allowed or not XML.</summary>
    public static XElement? Read(byte[] body)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes, IgnoreComments = true, IgnoreProcessingInstructions = true };
        try
        {
            using (var scan = XmlReader.Create(new MemoryStream(body), settings))
                while (scan.Read()) if (scan.Depth > MaxDepth) return null;
            using var reader = XmlReader.Create(new MemoryStream(body), settings);
            return XDocument.Load(reader).Root;
        }
        catch (XmlException) { return null; }
    }

    public static string ETag(DateTimeOffset modified, long size) => $"\"{modified.UtcTicks:x}-{size:x}\"";

    private static byte[] Write(Action<XmlWriter> content)
    {
        var buffer = new MemoryStream();
        using (var w = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = new UTF8Encoding(false) })) content(w);
        return buffer.ToArray();
    }

    /// <summary>Text the client may have sent or a disk may hold, without what XML cannot carry.</summary>
    public static string Clean(string value) => new([.. value.Where((c, i) => XmlConvert.IsXmlChar(c) || char.IsSurrogatePair(value, i) || (i > 0 && char.IsSurrogatePair(value, i - 1)))]);

    /// <summary>Whether a name can stand in an answer at all.</summary>
    public static bool Carries(string name) => Clean(name).Length == name.Length;

    /// <summary>The bytes the asked names take each time they are written into the answer (encoded, with their namespaces).</summary>
    public static int WrittenLength(IReadOnlyList<XName> asked) => Write(w =>
    {
        w.WriteStartElement("D", "prop", D);
        foreach (var name in asked)
        {
            w.WriteStartElement(name.LocalName, name.NamespaceName);
            w.WriteEndElement();
        }
        w.WriteEndElement();
    }).Length;

    private const int Piece = 32 * 1024;

    /// <summary>
    /// The 207 of a PROPFIND, written to <paramref name="to"/> in pieces as the resources come, so an answer of many thousand entries never stands in memory as a whole. Returns its length; stops soon after <paramref name="max"/> bytes (the length returned is then above it).
    /// With <see cref="Stream.Null"/> this measures the answer before the first byte goes out. <paramref name="asked"/>: the properties by name (null: all of them); <paramref name="namesOnly"/> for propname.
    /// </summary>
    public static async Task<long> MultiStatusAsync(Stream to, IEnumerable<DavResource> resources, IReadOnlyList<XName>? asked, bool namesOnly, Guid holder, long max, CancellationToken ct)
    {
        var buffer = new MemoryStream();
        long length = 0;
        using var w = XmlWriter.Create(buffer, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
        async Task SendAsync()
        {
            w.Flush();
            length += buffer.Length;
            await to.WriteAsync(buffer.GetBuffer().AsMemory(0, (int)buffer.Length), ct);
            buffer.SetLength(0);
        }
        w.WriteStartElement("D", "multistatus", D);
        foreach (var r in resources)
        {
            w.WriteStartElement("response", D);
            w.WriteElementString("href", D, r.Href);
            var names = asked ?? [.. Properties.Where(p => Has(r, p)).Select(p => Dav + p)];
            var known = names.Where(n => n.Namespace == Dav && Properties.Contains(n.LocalName) && Has(r, n.LocalName)).ToList();
            Propstat(w, "200 OK", known, n => Value(w, r, n.LocalName, namesOnly, holder));
            var unknown = names.Except(known).ToList();
            if (unknown.Count > 0) Propstat(w, "404 Not Found", unknown, _ => { });
            w.WriteEndElement();
            w.Flush();
            if (buffer.Length >= Piece) await SendAsync();
            if (length > max) return length;
        }
        w.WriteEndElement();
        await SendAsync();
        return length;
    }

    /// <summary>The 207 of a PROPPATCH: every property is "set" and nothing is kept (Windows sends the times and attributes of a file after every copy and takes anything else for a failure).</summary>
    public static byte[] Patched(string href, IReadOnlyList<XName> names) => Write(w =>
    {
        w.WriteStartElement("D", "multistatus", D);
        w.WriteStartElement("response", D);
        w.WriteElementString("href", D, href);
        Propstat(w, "200 OK", names, _ => { });
        w.WriteEndElement();
        w.WriteEndElement();
    });

    /// <summary>The answer of a LOCK.</summary>
    public static byte[] Locked(DavLock made, string href) => Write(w =>
    {
        w.WriteStartElement("D", "prop", D);
        w.WriteStartElement("lockdiscovery", D);
        Active(w, made, href, made.Holder);
        w.WriteEndElement();
        w.WriteEndElement();
    });

    public static byte[] Error(string condition) => Write(w =>
    {
        w.WriteStartElement("D", "error", D);
        w.WriteStartElement(condition, D);
        w.WriteEndElement();
        w.WriteEndElement();
    });

    private static bool Has(DavResource r, string property) => property switch
    {
        "getcontentlength" or "getetag" => !r.Folder,
        "getlastmodified" => r.Modified is not null,
        "creationdate" => r.Made is not null,
        _ => true,
    };

    private static void Propstat(XmlWriter w, string status, IReadOnlyList<XName> names, Action<XName> value)
    {
        w.WriteStartElement("propstat", D);
        w.WriteStartElement("prop", D);
        foreach (var name in names)
        {
            w.WriteStartElement(name.LocalName, name.NamespaceName);
            value(name);
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteElementString("status", D, "HTTP/1.1 " + status);
        w.WriteEndElement();
    }

    private static void Value(XmlWriter w, DavResource r, string property, bool namesOnly, Guid holder)
    {
        if (namesOnly) return;
        switch (property)
        {
            case "resourcetype": if (r.Folder) { w.WriteStartElement("collection", D); w.WriteEndElement(); } break;
            case "displayname": w.WriteString(r.Name); break;
            case "getcontentlength": w.WriteString(r.Size.ToString(CultureInfo.InvariantCulture)); break;
            case "getlastmodified": w.WriteString(r.Modified!.Value.UtcDateTime.ToString("R", CultureInfo.InvariantCulture)); break;
            case "creationdate": w.WriteString(r.Made!.Value.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture)); break;
            case "getetag": w.WriteString(ETag(r.Modified ?? DateTimeOffset.UnixEpoch, r.Size)); break;
            case "supportedlock":
                w.WriteStartElement("lockentry", D);
                w.WriteStartElement("lockscope", D); w.WriteStartElement("exclusive", D); w.WriteEndElement(); w.WriteEndElement();
                w.WriteStartElement("locktype", D); w.WriteStartElement("write", D); w.WriteEndElement(); w.WriteEndElement();
                w.WriteEndElement();
                break;
            case "lockdiscovery": foreach (var l in r.Locks) Active(w, l, r.Href, holder); break;
        }
    }

    private static void Active(XmlWriter w, DavLock l, string href, Guid holder)
    {
        w.WriteStartElement("activelock", D);
        w.WriteStartElement("locktype", D); w.WriteStartElement("write", D); w.WriteEndElement(); w.WriteEndElement();
        w.WriteStartElement("lockscope", D); w.WriteStartElement("exclusive", D); w.WriteEndElement(); w.WriteEndElement();
        w.WriteElementString("depth", D, l.Deep ? "infinity" : "0");
        // what the other one typed and their token are theirs: only the holder is told them
        if (l.Holder == holder && l.Owner.Length > 0) { w.WriteStartElement("owner", D); w.WriteElementString("href", D, l.Owner); w.WriteEndElement(); }
        w.WriteElementString("timeout", D, "Second-" + l.Seconds.ToString(CultureInfo.InvariantCulture));
        if (l.Holder == holder) { w.WriteStartElement("locktoken", D); w.WriteElementString("href", D, l.Token); w.WriteEndElement(); }
        w.WriteStartElement("lockroot", D); w.WriteElementString("href", D, href); w.WriteEndElement();
        w.WriteEndElement();
    }
}
