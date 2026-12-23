using System.Reflection;
using Base.Ui;
using Files.Explorer;

namespace Files.Tests.Explorer;

/// <summary>
/// The browser libraries of someone else (decision 23, base decision 420): the one page that loosens <c>style-src-elem</c> is listed, and every library keeps its VERSION and its LICENSE beside its files. Everything is made up (SEC-06).
/// </summary>
public sealed class VendorTests
{
    [Fact]
    public void Only_the_listed_pages_declare_the_style_nonce()
    {
        var found = typeof(FilesHost).Assembly.GetTypes().Where(t => t.GetCustomAttribute<PageAttribute>() is { StyleNonce: true }).Select(t => t.FullName!).Order().ToArray();
        Assert.Equal(["Files.Explorer.ViewPage"], found);         // the Word view makes one <style> element with the page's nonce
    }

    [Fact]
    public void Every_vendored_library_has_its_version_and_its_licence()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Files.slnx"))) dir = dir.Parent;
        var vendor = Path.Combine(dir!.FullName, "src", "Files", "Vendor");
        var libraries = Directory.GetDirectories(vendor);
        Assert.Equal(["docx-preview", "jszip", "pdfjs", "read-excel-file"], libraries.Select(Path.GetFileName).Order().ToArray());
        foreach (var lib in libraries)
        {
            Assert.True(File.Exists(Path.Combine(lib, "VERSION")), lib + " has no VERSION");
            Assert.NotEmpty(Directory.GetFiles(lib, "LICENSE*"));
        }
    }

    [Fact]
    public async Task The_viewer_answers_with_the_nonce_policy_and_the_libraries_come_from_this_server()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.csv", "x;y\n1;2\n");
        var page = await h.GetAsync("/files/view?" + ExplorerHost.Q("mine", "/a.csv"));
        Assert.Contains("name=\"style-nonce\"", page.Body);
        Assert.Contains("style-src-elem 'self' 'nonce-", page.Headers["Content-Security-Policy"]);
        Assert.DoesNotContain("unsafe-inline", page.Headers["Content-Security-Policy"]);
        Assert.Contains("ViewPage.js", page.Body);
        Assert.DoesNotContain("https://", page.Body);
    }

    [Fact]
    public async Task Every_library_the_viewer_is_told_of_answers_with_a_script()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "a.pdf", "%PDF-1.4");
        var page = await h.GetAsync("/files/view?" + ExplorerHost.Q("mine", "/a.pdf"));
        var told = System.Net.WebUtility.HtmlDecode(System.Text.RegularExpressions.Regex.Match(page.Body, "data-libs=\"([^\"]+)\"").Groups[1].Value);
        var libraries = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, string>>(told)!;
        Assert.Equal(["decoders", "docx", "pdf", "pdfWorker", "xlsx", "zip"], libraries.Keys.Order().ToArray());
        foreach (var (key, url) in libraries.Where(l => l.Key != "decoders"))
        {
            var file = await h.GetAsync(url);
            Assert.True(file.Status == System.Net.HttpStatusCode.OK && file.Headers["Content-Type"].Contains("javascript"), key + " " + url + " " + (int)file.Status);
        }
        // the worker asks for a decoder by a folder and a name: the door leads to the file, for these two names only and never for a stranger
        foreach (var name in ViewLibraries.Decoders)
        {
            var led = await h.GetAsync(libraries["decoders"] + name);
            Assert.Equal(System.Net.HttpStatusCode.Redirect, led.Status);
            Assert.Equal(System.Net.HttpStatusCode.OK, (await h.GetAsync(led.Headers["Location"])).Status);
            Assert.NotEqual(System.Net.HttpStatusCode.Redirect, (await h.GetAsync(libraries["decoders"] + name, "")).Status);
        }
        Assert.Equal(System.Net.HttpStatusCode.NotFound, (await h.GetAsync(libraries["decoders"] + "pdf.min.js")).Status);
    }
}
