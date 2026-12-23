using System.Net;
using System.Text.RegularExpressions;

namespace Files.Tests.Explorer;

/// <summary>
/// The scripts of the explorer (decision 16) own no text and no markup of their own (I18N-01, SEC-05): every word a script asks for arrives as a data attribute of the page that links it, and no script makes nodes from text. The editor and the viewer
/// are pages of the workspace, so they have a first state that works without script. Everything is made up (SEC-06).
/// </summary>
public sealed partial class ExplorerScriptTests
{
    private static string Source(string file)
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Files.slnx"))) dir = dir.Parent;
        return File.ReadAllText(Path.Combine(dir!.FullName, "src", "Files", "Pages", "Explorer", file));
    }

    [GeneratedRegex(@"files\.(?:fx|edit|vw)\.[a-z_]+")]
    private static partial Regex Keys();

    private static string Attribute(string key) => "data-t-" + key.Replace('.', '-').Replace('_', '-') + "=";

    [Fact]
    public async Task Every_word_a_script_asks_for_is_written_by_the_page_that_links_it_in_both_languages()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "docs/a.txt", "one");
        h.MineFile(h.AdminId, "pic.png", "x");
        var pages = new[]
        {
            ("FilesPage.js", "/files?place=mine"),
            ("EditorPage.js", "/files/edit?" + ExplorerHost.Q("mine", "/docs/a.txt")),
            ("ViewPage.js", "/files/view?" + ExplorerHost.Q("mine", "/pic.png")),
        };
        foreach (var (js, address) in pages)
        {
            var script = Source(js);
            var keys = Keys().Matches(script).Select(m => m.Value).Where(k => !k.EndsWith("_", StringComparison.Ordinal)).Distinct().ToList();
            Assert.NotEmpty(keys);
            foreach (var lang in new[] { "en", "de" })
            {
                var html = (await h.GetAsync(address, h.Admin, ("Accept-Language", lang))).Body;
                foreach (var key in keys) Assert.True(html.Contains(Attribute(key), StringComparison.Ordinal), $"{js} asks for {key}, which {address} does not write ({lang}).");
            }
        }
        // the column titles are built from a prefix
        foreach (var c in new[] { "name", "mod", "type", "size" }) Assert.Contains(Attribute("files.fx.col_" + c), (await h.GetAsync("/files?place=mine")).Body);
    }

    [Fact]
    public void No_two_functions_of_the_explorer_share_a_name()
    {
        // a second declaration silently wins over the first (the grid's tile was lost to the start page's)
        var names = Regex.Matches(Source("FilesPage.js"), @"^  (?:async )?function ([A-Za-z0-9_]+)", RegexOptions.Multiline).Select(m => m.Groups[1].Value).ToList();
        Assert.Empty(names.GroupBy(n => n).Where(g => g.Count() > 1).Select(g => g.Key));
    }

    [Fact]
    public void Types_have_the_badge_and_the_colour_the_owner_approved_and_pictures_ask_the_thumb_door()
    {
        var script = Source("FilesPage.js");
        var css = Source("FilesPage.css");
        var map = Regex.Match(script, @"const BADGE = \{(?<body>[^}]*)\}").Groups["body"].Value;
        var badge = Regex.Matches(map, @"'?(?<ext>[a-z0-9]+)'?: '(?<cls>[a-z]+)'").ToDictionary(m => m.Groups["ext"].Value, m => m.Groups["cls"].Value);
        foreach (var (ext, cls) in new[] { ("pdf", "pdf"), ("zip", "arc"), ("7z", "arc"), ("rar", "arc"), ("tar", "arc"), ("gz", "arc"), ("txt", "txt"), ("md", "md"), ("docx", "doc"), ("xlsx", "xls"), ("csv", "xls"), ("mp4", "vid"), ("mp3", "aud") })
            Assert.Equal(cls, badge[ext]);
        foreach (var (cls, colour) in new[] { ("pdf", "#d93025"), ("arc", "#8a5a00"), ("txt", "#5f6368"), ("md", "#1a73e8"), ("doc", "#2b579a"), ("xls", "#217346"), ("vid", "#7b1fa2"), ("aud", "#e8710a") })
            Assert.Contains($".fx-b-{cls} {{ --b: {colour}; }}", css);
        // a picture is a thumbnail from the thumb door, loaded lazily; a picture the door cannot make falls back to the icon
        Assert.Contains("const THUMB = new Set(['jpg', 'jpeg', 'png', 'gif', 'webp'])", script);
        Assert.Contains("/api/files/thumb?", script);
        Assert.Contains("loading: 'lazy', decoding: 'async'", script);
    }

    [Fact]
    public void Touch_is_decided_by_the_pointer_of_each_input_and_never_by_a_media_query()
    {
        var script = Source("FilesPage.js");
        Assert.DoesNotContain("matchMedia('(hover: none)')", script);
        Assert.Contains("const isTouchPointer = (type) => type === 'touch'", script);
        Assert.Contains("addEventListener('pointerdown', (ev) => { if (ev.pointerType) S.touch = isTouchPointer(ev.pointerType); }", script);
    }

    [Fact]
    public void Every_folder_change_is_a_history_entry_and_a_popstate_goes_to_that_folder()
    {
        var script = Source("FilesPage.js");
        Assert.Contains("history.pushState(null, '', href)", script);
        Assert.Contains("addEventListener('popstate'", script);
        // the address is never replaced behind the back of a folder change: it goes through setAddress, which pushes for a change and replaces for a tab switch, a reload and the first load
        Assert.DoesNotContain("history.replaceState(null, '', url(", script);
        Assert.Contains("hist = push ? 'push' : 'replace'", script);
        Assert.Contains("{ push: true, hist: 'none' }", script);
        foreach (var name in new[] { "switchTab", "closeTab" })
        {
            var body = script[script.IndexOf("async function " + name, StringComparison.Ordinal)..];
            body = body[..body.IndexOf("\n  }", StringComparison.Ordinal)];
            Assert.DoesNotContain("hist: 'push'", body);
        }
    }

    [Fact]
    public void A_saved_tab_whose_folder_is_gone_goes_quietly_to_start()
    {
        var script = Source("FilesPage.js");
        Assert.Contains("['files.not_found', 'files.invalid_path'].includes(e.code)", script);
        Assert.Contains("if (!S.ready) { if (!gone) fail(e);", script);
    }

    [Fact]
    public void While_a_folder_is_awaited_nothing_is_chosen_and_no_key_acts_and_an_upload_keeps_its_place()
    {
        var script = Source("FilesPage.js");
        Assert.Contains("S.rows = []; S.sel.clear(); S.bin.sel.clear(); S.anchor = S.cursor = -1;", script);
        Assert.Contains("S.writable && !atStart() && !S.waits", script);
        Assert.Contains("if (atStart() || S.waits) return;", script);
        Assert.DoesNotContain("sendFile(f, S.place", script);
        // "select all" waits for the rest of the folder it was said in, never for the next one
        Assert.Contains("token = ++loadToken;\n    S.wantsAll = false;", script);
        Assert.Contains("if (S.sel.size) S.wantsAll = false;", script);
        // what is replaced for good is said before, in the editor too
        Assert.Contains("final: forGood", Source("EditorPage.js"));
        Assert.Contains("code === 'files.trash_other_disk'", Source("EditorPage.js"));
        Assert.Contains("own ? t('files.fx.replace_text', f.name) : gone", script);
        Assert.Contains("own ? '1' : 'final'", script);
    }

    [Fact]
    public void The_search_field_asks_the_search_door_a_moment_later_from_two_characters_and_never_in_Drive()
    {
        var script = Source("FilesPage.js");
        Assert.Contains("/api/files/search?${q(place, path)}&q=${encodeURIComponent(query)}", script);
        Assert.Contains("S.filter.length < 2 || !canSearch()", script);
        Assert.Contains("}, ownPlace() ? 300 : 700);", script);
        Assert.Contains("!isDrive(S.place) && !atStart()", script);
        Assert.Contains("searching?.abort();", script);
        // the filter of the open folder stays the first answer, and an empty result is one message in the middle of the list, not a tile
        Assert.Contains("S.found || !S.filter || e.name.toLowerCase().includes(S.filter)", script);
        Assert.Contains("fx-tbody-empty", script);
        Assert.Contains(".fx-tbody-empty", Source("FilesPage.css"));
    }

    [Fact]
    public void What_was_made_or_changed_is_chosen_after_the_folder_reloads_and_the_details_count_is_fresh()
    {
        var script = Source("FilesPage.js");
        // rename, new folder, new file, upload and paste hand the paths of the new or changed items to the reload
        Assert.Contains("refreshAfter([join(parentOf(e.path), name.trim())])", script);
        Assert.Equal(2, Regex.Matches(script, Regex.Escape("refreshAfter([join(S.path, name.trim())])")).Count);
        Assert.Contains("refreshAfter(place === S.place && dir === S.path ? made : null)", script);
        Assert.Contains("refreshAfter(here ? paths.map((p) => join(toDir, nameOf(p))) : null)", script);
        Assert.Contains("if (S.sel.size) showChosen();", script);
        Assert.Contains("scrollIntoView({ block: 'nearest', inline: 'nearest' })", script);
        Assert.Contains("const k = [kind, S.place, S.path, S.entries.length,", script);
    }

    [Fact]
    public void A_selection_on_a_phone_shows_its_count_once_and_hides_the_plus()
    {
        Assert.DoesNotContain("fx-pill-n", Source("FilesPage.js"));
        // the + stands in the phone's top bar and gives way while something is chosen (on the start page nothing can be; there it uploads, decision 138)
        Assert.Contains("pNew.hidden = !atHome() && (!w || n > 0);", Source("FilesPage.js"));
    }

    [Fact]
    public void Phone_menu_rows_are_at_least_44_px()
    {
        var css = Source("FilesPage.css");
        Assert.Contains(".fx-mi { height: 44px; }", css);
    }

    [Fact]
    public void The_explorer_fills_the_window_on_a_computer_and_the_page_does_not_scroll()
    {
        var css = Source("FilesPage.css");
        Assert.Contains(".fx-page { --fx-h: calc(100dvh - 84px - var(--s4)); }", css);
        Assert.Contains(".shell .shell-main:has(.fx-page) { padding-bottom: var(--s4) !important; }", css);
    }

    [Fact]
    public void Below_1100_px_the_details_open_over_the_list()
    {
        var css = Source("FilesPage.css");
        Assert.Contains("@media (max-width: 1100px) and (min-width: 900px)", css);
        Assert.Contains(".fx-details { position: absolute;", css);
        // a button without its word keeps its name for screen readers and as a title
        Assert.Contains("title: label, 'aria-label': label, onclick }, icon(ic), el('span', { text: label }), after)", Source("FilesPage.js"));
    }

    [Fact]
    public void Tile_names_wrap_to_two_lines_and_a_thumbnail_that_does_not_come_is_a_badge_never_an_empty_box()
    {
        var css = Source("FilesPage.css");
        var script = Source("FilesPage.js");
        Assert.Contains("-webkit-line-clamp: 2", css);
        Assert.Contains("grid-template-columns: repeat(3, minmax(0, 1fr))", css);
        Assert.Contains(".fx-thumb img.loaded { opacity: 1; }", css);
        Assert.Contains("img.addEventListener('load', () => img.classList.add('loaded'))", script);
        Assert.Contains("box.replaceWith(typeBadge(e, 'txt'))", script);
    }

    [Fact]
    public void No_script_of_the_explorer_makes_markup_from_text()
    {
        foreach (var js in new[] { "FilesPage.js", "EditorPage.js", "ViewPage.js", "BarKeys.js", "JobPage.js", "UploadPage.js" })
        {
            var script = Source(js);
            Assert.DoesNotContain("innerHTML", script);
            Assert.DoesNotContain("insertAdjacentHTML", script);
            Assert.DoesNotContain("outerHTML", script);
            Assert.DoesNotMatch(@"\beval\(|new Function\(|document\.write\(", script);
        }
    }

    [Fact]
    public async Task The_explorer_page_keeps_its_first_state_for_a_browser_without_script_and_links_the_script()
    {
        await using var h = await ExplorerHost.StartAsync();
        h.MineFile(h.AdminId, "docs/a.txt", "one");
        var page = await h.GetAsync("/files?place=mine&path=%2Fdocs");
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("id=\"fx\"", page.Body);
        Assert.Contains("a.txt", page.Body);                       // the server's own table
        Assert.Contains("FilesPage.js", page.Body);
        Assert.Contains("FilesPage.css", page.Body);
        Assert.Contains("data-plain", (await h.GetAsync("/files?place=mine&plain=1")).Body);
    }

    [Fact]
    public async Task The_editor_saves_from_its_form_without_script_and_never_overwrites_a_changed_file_or_another_persons()
    {
        await using var h = await ExplorerHost.StartAsync();
        var file = h.MineFile(h.AdminId, "n.txt", "line one\r\nline two\r\n");
        var page = await h.GetAsync("/files/edit?" + ExplorerHost.Q("mine", "/n.txt"));
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("<textarea", page.Body);
        Assert.Contains("line one", page.Body);
        Assert.Contains("value=\"crlf\"", page.Body);
        // a post as the form sends it (CRLF in a textarea); the line ends of the file stay what they were
        var ok = await h.PostAsync("/files/edit?" + ExplorerHost.Q("mine", "/n.txt"), h.Admin, ("text", "line one\r\nline 2\r\n"), ("size", new FileInfo(file).Length.ToString()), ("eol", "crlf"));
        Assert.Equal(HttpStatusCode.SeeOther, ok.Status);
        Assert.Equal("line one\r\nline 2\r\n", File.ReadAllText(file));
        // the size read is no more the size of the file: it was changed meanwhile
        var stale = await h.PostAsync("/files/edit?" + ExplorerHost.Q("mine", "/n.txt"), h.Admin, ("text", "x"), ("size", "3"), ("eol", "lf"));
        Assert.NotEqual(HttpStatusCode.SeeOther, stale.Status);
        Assert.Equal("line one\r\nline 2\r\n", File.ReadAllText(file));
        // B opens and posts the same path: B's own folder has no such file
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/files/edit?" + ExplorerHost.Q("mine", "/n.txt"), h.Member)).Status);
        var other = await h.PostAsync("/files/edit?" + ExplorerHost.Q("mine", "/n.txt"), h.Member, ("text", "hacked"), ("size", "18"), ("eol", "lf"));
        Assert.NotEqual(HttpStatusCode.SeeOther, other.Status);
        Assert.Equal("line one\r\nline 2\r\n", File.ReadAllText(file));
        // a text that is no text has no editor, and the history says what was saved
        File.WriteAllBytes(Path.Combine(h.Mine(h.AdminId), "bin.dat"), [0, 1, 2, 0]);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/files/edit?" + ExplorerHost.Q("mine", "/bin.dat"))).Status);
        Assert.Equal(1, await h.CountAsync("select count(*) from files_audit where action = 'save' and result = 'ok' and user_id = $1", h.AdminId));
    }
}
