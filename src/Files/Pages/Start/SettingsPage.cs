using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace Files.Start;

/// <summary>The foot place of the settings (the gear): one page inside the app's menu with the areas as sections, Personal first, then Administration (base decision 488). The areas: the explorer's settings (<c>/files/settings</c>), the history, people, and the pages of the base.</summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title");
        page.Add(new SettingsAreas());     // the areas as sections, on every width (decision 488)
    }
}
