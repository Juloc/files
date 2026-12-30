using Base.Ui;

namespace Base.Web.Catalogue;

/// <summary>The examples of the parts of a file explorer. Same rules as <c>CatalogueExamples.cs</c>.</summary>
internal static partial class CatalogueExamples
{
    [Example("Files", "Places as a tree", "SideTree and SideRow: the places of the side menu with their levels; a line may carry a menu for the right click. A heading is a row of its own.", typeof(SideTree))]
    private static IComponent SideTreeExample()
    {
        // show
        return new SideTree(
        [
            new SideRow("/base/catalog", "folder") { Text = "My files", Current = true, Menu = "folder", Value = "my" },
            new SideRow("/base/catalog", "folder") { Text = "Projects with a name that is far longer than the menu is wide", Depth = 1, Menu = "folder", Value = "projects" },
            new SideRow("/base/catalog", "folder") { Text = "Garden", Depth = 2 },
            new SideRow("", "") { HeadKey = "file.actions" },
            new SideRow("/base/catalog", "star") { Text = "Receipts" },
        ])
        { Menus = new Dictionary<string, IReadOnlyList<MenuItem>> { ["folder"] = [MenuItem.Link("file.actions", "/base/catalog?open={v}", "folder")] } };
        // end
    }

    [Example("Files", "File pictures and names", "FileMark: a folder, a thumbnail, the ending on the colour of its kind, or a plain sheet, beside a name that may be very long.", typeof(FileMark))]
    private static IComponent FileMarkExample()
    {
        // show
        static IComponent Line(FileMark mark, string name) => new FileMarkLine(mark, name);
        return new El(Tag.Div,
            Line(new FileMark { Folder = true }, "Holiday pictures"),
            Line(new FileMark { Kind = "pdf", Ending = "pdf" }, "Invoice.pdf"),
            Line(new FileMark { Kind = "xls", Ending = "xlsx" }, "A sheet with a name long enough to wrap on a narrow phone.xlsx"),
            Line(new FileMark(), "without-ending")).Class("stack");
        // end
    }

    [Example("Files", "Folder as tiles and as names", "EntryTiles: a box that chooses, the picture and name as one link and the entry's menu; Names makes it a compact list. ListTray puts the one bar and the count over it. A right click or a long press opens the menu.", typeof(EntryTiles), typeof(ListTray), Wide = true)]
    private static IComponent EntryTilesExample()
    {
        // show
        static EntryTile One(string name, bool folder) => new("/base/catalog", name, name, new FileMark { Folder = folder }, (ref Html h) => h.Text(name), new Menu("file.actions", MenuItem.Link("file.actions", "/base/catalog", "folder")));
        static IComponent Tiles(bool names) => new EntryTiles([One("Projects", true), One("Notes with a very long name.txt", false), One("Picture.png", false)], "file.actions", "catalog-tiles", "p",
            new EmptyState("folder", "file.actions", "file.actions")) { Names = names };
        return new El(Tag.Div,
            new ListTray(new Toolbar("file.actions", "/base/catalog"), new Text("3 entries"), Tiles(false)),
            // on one of several chosen entries the pointer's menu holds these keys of the selection
            new Button("file.actions") { FormId = "catalog-tiles", Name = "do", Value = "zip" },
            Tiles(true)).Class("stack");
        // end
    }

    [Example("Files", "Places with their space", "PlaceTiles and PlaceTile: a drive, a machine or a way to add one, with a meter of the free space where it is known.", typeof(PlaceTiles), Wide = true)]
    private static IComponent PlaceTilesExample()
    {
        // show
        return new PlaceTiles("file.actions",
        [
            new PlaceTile("/base/catalog", "folder", new Text("My files")) { Free = 400_000_000_000, Total = 1_000_000_000_000 },
            new PlaceTile("/base/catalog", "database", new Text("Storage box with a long name in the cellar")) { Used = 12_000_000 },
            new PlaceTile("/base/catalog", Ic.Plus, new Text("Add a machine")) { Line = "over the network" },
        ]);
        // end
    }

    [Example("Files", "Pages of a long list and a picture", "PageLinks: the pages of a long list as plain links. Figure: a picture in a card, never wider; Whole shows it at any height.", typeof(PageLinks), typeof(Figure))]
    private static IComponent PageLinksExample()
    {
        // show
        return new El(Tag.Div,
            new PageLinks(n => "/base/catalog?page=" + n, 3, 9),
            new Figure(CatalogueSamplePages.Path("screen-1"), "A sample picture"),
            new Figure(CatalogueSamplePages.Path("screen-2"), "A sample picture") { Whole = true }).Class("stack");
        // end
    }

    [Example("Files", "Menu of the empty room", "SurfaceMenu: a right click or a long press on the empty room of the page opens these lines at the pointer. FileMoves is the look of what a script shows while files are taken or dragged.", typeof(SurfaceMenu), typeof(FileMoves))]
    private static IComponent SurfaceMenuExample()
    {
        // show
        return new El(Tag.Div,
            new Muted("file.actions"),
            new SurfaceMenu(MenuItem.Link("file.actions", "/base/catalog", "folder")),
            new FileMoves()).Class("stack");
        // end
    }

    [Example("Files", "Editor and viewer", "TextEditor and FileStage: the room of an editor or a viewer that fills the window; without script what is inside stands there, the app's script takes over with the classes of their style.", typeof(TextEditor), typeof(FileStage), Wide = true)]
    private static IComponent StageExample()
    {
        // show
        return new El(Tag.Div,
            new TextEditor((ref Html h) => { }, new Muted("file.actions")),
            new FileStage((ref Html h) => { }, new Muted("file.actions"))).Class("stack");
        // end
    }

    [Example("Files", "Asking a person in", "AskBox and AskQuestion: who asks, what it may do and the keys in columns (Layout ask-keys). ScrollList: choices that scroll in themselves.", typeof(AskBox), typeof(AskQuestion), typeof(ScrollList))]
    private static IComponent AskExample()
    {
        // show
        return new El(Tag.Div,
            new AskBox(new AskQuestion(new Text("\"Workshop\" wants to connect as a drive.")), new El(Tag.Div, new Button("file.actions")).Class("ask-keys")),
            new ScrollList(new Muted("file.actions"), new Muted("file.actions"))).Class("stack");
        // end
    }

    private sealed class FileMarkLine(FileMark mark, string name) : IComponent
    {
        public void Write(ref Html h) => mark.Entry(ref h, (ref Html h) => h.Text(name));
    }
}
