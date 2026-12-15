using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Connections;

namespace Files.Explorer;

/// <summary>
/// "Add a machine" for a person WITHOUT JulOS (decision 69, picture g2): the address and a name, nothing else; the first opening asks once for a user name and a password (the logon card). With JulOS the machines are JulOS's hosts and this page is refused
/// (<c>julos_mode</c>), as the service refuses too. Adding asks nothing more than the form (decision 72). After success the person is back at the start page with the new drive.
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

/// <summary>
/// "Remove machine" / "Forget sign-in" (decision 69, 72): an own machine is removed from Files with its remembered password, a JulOS host only forgets its saved logon. It deletes a stored secret, so it is a critical step (AUTH-15): the question's button carries the purpose
/// of <see cref="RemoveMachine"/> and without it nothing changes. The explorer's menu links here; without script it works as it is.
/// </summary>
[Page(FileLinks.Root + "/machines/remove", Permissions.Session, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class RemoveMachinePage(RemoveMachine remove) : Page
{
    private string _id = "", _name = "";

    public override ValueTask Load(PageContext c) { Read(c); return ValueTask.CompletedTask; }

    private void Read(PageContext c) { _id = c.Query("id") ?? ""; _name = c.Query("name") ?? ""; }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        Read(c);
        var result = await c.Run(remove, _id);
        return result.Ok ? PageResult.Redirect(FileLinks.Root + "?view=start", "files.machine_removed") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var julos = _id.StartsWith("h-", StringComparison.Ordinal);
        var back = FileLinks.Folder(_id);
        page.Title(julos ? "files.fx.machine_forget" : "files.fx.machine_remove").AddDialog(new ConfirmDialog(julos ? "files.fx.machine_forget" : "files.fx.machine_remove",
            [new Muted(new Say(julos ? "files.machine_forget_q" : "files.machine_remove_q", ("name", _name.Length > 100 ? _name[..100] : _name)))],
            julos ? "files.fx.machine_forget" : "files.fx.machine_remove", FileLinks.Root + "/machines/remove?id=" + Uri.EscapeDataString(_id) + "&name=" + Uri.EscapeDataString(_name), back, problem: Form.Problem)
        { Confirms = RemoveMachine.Purpose });
    }
}
