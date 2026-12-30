using Base.Ui;

namespace Files.Explorer;

internal sealed class Stamped(DateTimeOffset at, string? by) : IComponent
{
    public void Write(ref Html h)
    {
        h.At(at);
        if (by is not null) { h.Text(" · "); h.Text(by); }
    }
}

/// <summary>Parts side by side, wrapping.</summary>
internal sealed class Row(params IComponent[] parts) : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("cluster"u8);
        foreach (var p in parts) p.Write(ref h);
        h.Close(Tag.Div);
    }
}

/// <summary>A text with a number of the page in it (<c>{0}</c>), written in the person's format.</summary>
internal sealed class Counted(string key, long count) : IComponent
{
    public void Write(ref Html h) => h.T(key, [("0", Fmt.Number(ref h, count, 0))]);
}

/// <summary>What <c>FilesPage.js</c> needs to know of the folder: where it is, whether it may be written, and the words it says (I18N-01).</summary>
internal sealed class ScriptFacts(FilePlace place, string path, bool writable, Guid session) : IComponent
{
    private static readonly string[] Words = ["files.fx.uploading", "files.fx.replace_text", "files.fx.replace_gone", "files.fx.trashed_n", "files.fx.undo", "files.fx.path_copied",
        "files.fx.paste_n", "files.fx.took_copy_one", "files.fx.took_copy_n", "files.fx.took_copy_folder", "files.fx.took_copy_items", "files.fx.took_cut_one", "files.fx.took_cut_n", "files.fx.took_cut_folder", "files.fx.took_cut_items", "files.fx.cut_no"];
    private static readonly Attr DataPlace = Attr.Data("place"), DataDir = Attr.Data("dir"), DataWrite = Attr.Data("write"), DataOwn = Attr.Data("own"), DataNas = Attr.Data("nas"), DataWho = Attr.Data("who"), DataWhy = Attr.Data("why");

    public void Write(ref Html h)
    {
        h.Use("c/Toast.css");
        h.Open(Tag.Div); h.Set(Attr.Id, "fx-at"); h.Flag(Attr.Hidden);
        h.Set(DataPlace, place.Id); h.Set(DataDir, path); h.Set(DataWrite, writable ? "1" : "0");
        if (FilePlaces.IsLocal(place.Id)) h.Set(DataOwn, "1");
        if (place.Nas) h.Set(DataNas, "1");
        h.Set(DataWho, session.ToString("N"));          // what was copied or cut is this sign-in's only
        // why nothing can be pasted here, said on Ctrl+V
        if (!writable) h.AttrT(DataWhy, PlaceAccess.Refusal(place) is { } refusal ? "err.files." + refusal : "files.fx.paste_no_write");
        FxTexts.Write(ref h, Words);
        FxTexts.Write(ref h, FxTexts.ErrorCodes.Select(c => "err.files." + c));
        h.Close(Tag.Div);
    }
}
