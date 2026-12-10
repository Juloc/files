using Base.Service;
using Base.Ui;
using Base.Web.Pages;

namespace Files.Start;

/// <summary>The foot place of the settings (the gear): a phone gets the list of the areas, a wide screen the choice in the side menu. The areas: the explorer's settings (<c>/files/settings</c>), the history, people, and the pages of the base.</summary>
[Page("/settings", Permissions.Session, MaxBody = 4096)]
public sealed class SettingsPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("settings.title");
        page.Add(new SettingsAreas());     // a phone: the list of the areas (decision 422)
        // a wide screen has the areas in the side menu, so this page only asks for a choice (the list above is hidden from 900 px)
        page.Add(new Pick());
    }
}

/// <summary>The wide screen's "choose an area" in a box that app.css hides on a phone.</summary>
internal sealed class Pick : IComponent
{
    public void Write(ref Html h)
    {
        h.Open(Tag.Div); h.Class("settings-pick"u8);
        new Card(null, new EmptyState("sliders", "files.settings_pick", "files.settings_pick_text")).Write(ref h);
        h.Close(Tag.Div);
    }
}
