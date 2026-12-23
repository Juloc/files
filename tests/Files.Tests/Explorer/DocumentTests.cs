using System.IO.Compression;
using System.Text;
using Files.Documents;
using Files.Tools;

namespace Files.Tests.Explorer;

/// <summary>The text of documents for the AI (decision 123): Word and Excel files made here, a PDF of one page, the limits, and the release that every question is checked against. Everything is made up (SEC-06).</summary>
public sealed class DocumentTests
{
    private const string W = "xmlns:w=\"http://schemas.openxmlformats.org/wordprocessingml/2006/main\"", S = "xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"";

    private static byte[] Zip(params (string Name, string Text)[] parts)
    {
        var file = new MemoryStream();
        using (var zip = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
            foreach (var (name, text) in parts) { using var to = zip.CreateEntry(name).Open(); to.Write(Encoding.UTF8.GetBytes(text)); }
        return file.ToArray();
    }

    private static byte[] Word(string body) => Zip(("word/document.xml", $"<w:document {W}><w:body>{body}</w:body></w:document>"));
    private static string P(string text) => $"<w:p><w:r><w:t>{text}</w:t></w:r></w:p>";

    private static byte[] Excel(string rows, string book = "") => Zip(
        ("xl/workbook.xml", $"<workbook {S} xmlns:r=\"http://schemas.openxmlformats.org/officeDocument/2006/relationships\">{book}<sheets><sheet name=\"Kosten\" sheetId=\"1\" r:id=\"rId7\"/></sheets></workbook>"),
        ("xl/_rels/workbook.xml.rels", "<Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"><Relationship Id=\"rId7\" Target=\"worksheets/sheet1.xml\"/></Relationships>"),
        ("xl/sharedStrings.xml", $"<sst {S}><si><t>Posten</t></si><si><r><t>Hin</t></r><r><t>fahrt</t></r><rPh><t>no</t></rPh></si></sst>"),
        ("xl/styles.xml", $"<styleSheet {S}><numFmts><numFmt numFmtId=\"164\" formatCode=\"dd.mm.yyyy\"/></numFmts><cellStyleXfs><xf numFmtId=\"14\"/></cellStyleXfs><cellXfs><xf numFmtId=\"0\"/><xf numFmtId=\"164\"/></cellXfs></styleSheet>"),
        ("xl/worksheets/sheet1.xml", $"<worksheet {S}><sheetData>{rows}</sheetData></worksheet>"));

    [Fact]
    public void A_Word_file_gives_its_paragraphs_and_the_cells_of_a_table_on_one_line()
    {
        var file = Word(P("Hallo &amp; Welt") + "<w:p><w:r><w:t>a</w:t><w:tab/><w:t>b</w:t></w:r><w:del><w:r><w:delText>weg</w:delText></w:r></w:del></w:p>"
            + $"<w:tbl><w:tr><w:tc>{P("Ort")}</w:tc><w:tc>{P("Preis")}</w:tc></w:tr><w:tr><w:tc>{P("Rom")}</w:tc><w:tc>{P("12")}</w:tc></w:tr></w:tbl>");
        var (text, cut) = OfficeText.Word(new MemoryStream(file), CancellationToken.None);
        Assert.Equal("Hallo & Welt\na\tb\nOrt\tPreis\nRom\t12", text);
        Assert.False(cut);
    }

    [Fact]
    public void An_Excel_file_gives_its_sheets_with_texts_numbers_dates_and_the_empty_cells_between()
    {
        var file = Excel("<row r=\"1\"><c r=\"A1\" t=\"s\"><v>0</v></c><c r=\"C1\" t=\"s\"><v>1</v></c></row><row r=\"2\"><c r=\"A2\" s=\"1\"><v>46379</v></c><c r=\"B2\"><f>1+1</f><v>2</v></c><c r=\"C2\" t=\"b\"><v>1</v></c><c r=\"D2\" t=\"inlineStr\"><is><t>x</t></is></c></row>");
        var (text, cut) = OfficeText.Excel(new MemoryStream(file), CancellationToken.None);
        Assert.Equal("# Kosten\nPosten\t\tHinfahrt\n2026-12-23\t2\tTRUE\tx", text);
        Assert.False(cut);
        Assert.Contains("2030-12-24", OfficeText.Excel(new MemoryStream(Excel("<row><c s=\"1\"><v>46379</v></c></row>", "<workbookPr date1904=\"1\"/>")), CancellationToken.None).Text);
        Assert.True(OfficeText.Excel(new MemoryStream(Excel("<row><c r=\"ZZ1\"><v>1</v></c></row>")), CancellationToken.None).Cut);
    }

    [Theory]
    [InlineData("dd.mm.yyyy", true)]
    [InlineData("[$-407]d. mmmm yyyy", true)]
    [InlineData("0.00 \"Tage\"", false)]
    [InlineData("[Red]0.00", false)]
    [InlineData("[h]:mm", false)]
    [InlineData("#,##0\\ d", true)]
    [InlineData("General", false)]
    public void A_format_is_a_dates_or_not(string format, bool date) => Assert.Equal(date, OfficeText.IsDate(format));

    [Fact]
    public void A_file_that_attacks_the_reader_is_refused()
    {
        void Refused(byte[] file) => Assert.ThrowsAny<Exception>(() => OfficeText.Word(new MemoryStream(file), CancellationToken.None));
        Refused(Zip(("word/document.xml", $"<!DOCTYPE d [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><w:document {W}><w:p><w:r><w:t>&x;</w:t></w:r></w:p></w:document>")));
        Refused(Zip(("other.xml", "<a/>")));
        Refused("no zip"u8.ToArray());
        Refused(Zip(("word/document.xml", new string(' ', (int)OfficeText.MaxUnpacked + 10))));
        Refused(Zip([.. Enumerable.Range(0, OfficeText.MaxParts + 1).Select(i => ("p" + i, ""))]));
    }

    [Fact]
    public void A_long_text_comes_in_parts_that_are_the_whole_text_again()
    {
        var text = string.Concat(Enumerable.Range(0, 9000).Select(i => $"Zeile {i} \"ä\"\n"));
        var parts = ReadDocumentText.PartsOf(text);
        Assert.True(parts.Count > 1);
        Assert.Equal(text, string.Concat(parts));
        Assert.All(parts, p => Assert.False(AiAnswer.Fit(p).Cut));
        Assert.Equal([""], ReadDocumentText.PartsOf(""));
    }

    /// <summary>A PDF of one page with this line, its table of contents true to the byte.</summary>
    private static string Pdf(string line)
    {
        var draw = $"BT /F1 18 Tf 20 100 Td ({line}) Tj ET";
        string[] objects = ["<</Type/Catalog/Pages 2 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 200]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>",
            $"<</Length {draw.Length}>>\nstream\n{draw}\nendstream", "<</Type/Font/Subtype/Type1/BaseFont/Helvetica/Encoding/WinAnsiEncoding>>"];
        var file = new StringBuilder("%PDF-1.4\n");
        var at = new List<int>();
        for (var i = 0; i < objects.Length; i++) { at.Add(file.Length); file.Append(i + 1).Append(" 0 obj\n").Append(objects[i]).Append("\nendobj\n"); }
        var table = file.Length;
        file.Append("xref\n0 6\n0000000000 65535 f \n");
        foreach (var o in at) file.Append(o.ToString("D10")).Append(" 00000 n \n");
        return file.Append("trailer\n<</Root 1 0 R/Size 6>>\nstartxref\n").Append(table).Append("\n%%EOF\n").ToString();
    }

    [Fact]
    public async Task The_AI_reads_documents_in_released_folders_only_and_no_longer_when_the_release_ends()
    {
        await using var h = await ExplorerHost.StartAsync();
        var mine = h.Mine(h.AdminId);
        Directory.CreateDirectory(Path.Combine(mine, "Reise"));
        await File.WriteAllBytesAsync(Path.Combine(mine, "Reise", "brief.docx"), Word(P("Liebe Oma")));
        await File.WriteAllBytesAsync(Path.Combine(mine, "geheim.docx"), Word(P("nur ich")));
        await File.WriteAllTextAsync(Path.Combine(mine, "Reise", "plan.pdf"), Pdf("Reiseplan Rom"));
        await File.WriteAllTextAsync(Path.Combine(mine, "Reise", "kaputt.docx"), "no zip");
        await File.WriteAllTextAsync(Path.Combine(mine, "Reise", "notiz.txt"), "x");
        var token = await h.TokenAsync(h.AdminId);
        await h.ReleaseAsync(h.Admin, "mine", "/Reise");
        async Task<(bool Error, string Text)> Ask(string path, int page = 1)
        {
            for (var i = 0; ; i++)
            {
                var a = await h.CallAsync(token, "read_document_text", new { place = "mine", path, page });
                if (a.Error || !a.Text.Contains("\"reading\"") || i > 20) return a;
                await Task.Delay(500);
            }
        }
        var letter = await Ask("/Reise/brief.docx");
        Assert.False(letter.Error, letter.Text);
        Assert.Contains("Liebe Oma", letter.Text);
        var plan = await Ask("/Reise/plan.pdf");
        Assert.False(plan.Error, plan.Text);
        Assert.Contains("Reiseplan Rom", plan.Text);
        Assert.Contains("document_page", (await Ask("/Reise/plan.pdf", 2)).Text);
        Assert.Contains("document_page", (await Ask("/Reise/brief.docx", 2)).Text);
        Assert.Contains("document_unreadable", (await Ask("/Reise/kaputt.docx")).Text);
        Assert.Contains("not_document", (await Ask("/Reise/notiz.txt")).Text);
        var secret = await Ask("/geheim.docx");
        Assert.True(secret.Error);
        Assert.DoesNotContain("nur ich", secret.Text);
        // another person's token, and the same question after the release ended: what was read before is not told
        Assert.DoesNotContain("Oma", (await h.CallAsync(await h.TokenAsync(h.MemberId), "read_document_text", new { place = "mine", path = "/Reise/brief.docx" })).Text);
        await h.ReleaseAsync(h.Admin, "mine", "/Reise", released: false);
        var after = await Ask("/Reise/brief.docx");
        Assert.True(after.Error);
        Assert.DoesNotContain("Oma", after.Text);
        Assert.Empty(Directory.EnumerateFiles(Path.Combine(h.Root, "data", "cache", "tmp"), "*.doc"));
    }
}
