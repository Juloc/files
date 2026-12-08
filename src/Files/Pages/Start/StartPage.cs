using Base.Service;
using Base.Ui;

namespace Files.Start;

/// <summary>
/// The start page of the app is the explorer (decision 12): "/" moves on to the explorer's address <c>/files</c> at once. The explorer keeps its own address, so every link, ticket and history line names it.
/// </summary>
[Page("/", Permissions.Session)]
public sealed class StartPage : Page
{
    public override ValueTask Load(PageContext c)
    {
        c.Redirect(Explorer.FileLinks.Root);
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) { }
}
