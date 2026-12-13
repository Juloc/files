using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Connections;

namespace Files.Explorer;

/// <summary>
/// "Add a machine" for a person WITHOUT JulOS (decision 69, picture g2): the address and a name, nothing else; the first opening asks once for a user name and a password (the logon card). With JulOS the machines are JulOS's hosts and this page is refused
/// (<c>julos_mode</c>), as the service refuses too. Adding is a change that asks for a fresh proof (AUTH-15): the base shows the question and runs the post again after it. After success the person is back at the start page with the new drive.
/// </summary>
[Page(FileLinks.Root + "/machines/add", Permissions.Session, MaxBody = 8192)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class AddMachinePage(ReadMachineMode mode, AddMachine add) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        var m = await c.Run(mode, default);
        if (!m.Ok) { c.Fail(m.Error!); return; }
        if (m.Value.Julos) c.Fail(FileErrors.Of("julos_mode"));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(add, new MachineInput(form.Get("address"), form.Get("name")));
        return result.Ok ? PageResult.Redirect(FileLinks.Root + "?view=start", "files.machine_added") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("files.machine_add").Sub("files.machine_add_sub").Back(FileLinks.Root + "?view=start");
        page.Add(new Card(null,
            new ProblemNotice(Form.Problem),
            new Form(FileLinks.Root + "/machines/add",
                new FormControl("address", "files.machine_address", Form, maxLength: ConnectionInput.MaxAddress).Hint("files.machine_address_hint").Hints("off").Raw().Required().Autofocus(),
                new FormControl("name", "files.machine_name", Form, maxLength: MachineInput.MaxName).Hints("off").Required(),
                new Muted("files.machine_first"),
                new El(Tag.Div, new LinkButton(FileLinks.Root + "?view=start", "common.cancel", ButtonKind.Quiet), new Button("files.machine_add_go", ButtonKind.Primary) { IconName = Ic.Plus }).Class("form-actions"))));
    }
}
