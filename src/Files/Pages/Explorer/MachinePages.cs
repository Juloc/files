using Base.Core;
using Base.Service;
using Base.Ui;
using Files.Connections;

namespace Files.Explorer;

/// <summary>
/// "Add a machine" (decision 69, picture g2; beside JulOS's machines since decision 137): the address and a name, nothing else; the first opening asks once for a user name and a password (the logon card).  Adding asks nothing more than the form (decision 72). After success the person is back at the start page with the new drive.
/// </summary>
[Page(FileLinks.Root + "/machines/add", Permissions.Session, MaxBody = 8192)]
[Budget(Calls = 3, Trips = 3, Kb = 100)]
public sealed class AddMachinePage(AddMachine add) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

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
                new El(Tag.Div, new LinkButton(FileLinks.Root + "?view=start", "common.cancel", ButtonKind.Quiet) { Back = true }, new Button("files.machine_add_go", ButtonKind.Primary) { IconName = Ic.Plus }).Class("form-actions"))));
    }
}

/// <summary>"Read only" or "read and write" of one machine without script (decision 139): the button of the folder's page posts here and the folder opens again. The script asks the door.</summary>
[Page(FileLinks.Root + "/machines/access", Permissions.Session, MaxBody = 4096, PostOnly = true)]
[Budget(Calls = 1, Trips = 4, Kb = 100)]
public sealed class MachineAccessPage(SetMachineAccess set) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = c.Query("id") ?? "";
        var result = await c.Run(set, new MachineAccessInput(id, form.Get("access") != FilePlace.Writes));
        return result.Ok ? PageResult.Redirect(FileLinks.Folder(id)) : PageResult.Fail(result.Error!);
    }

    public override void Define(PageBody page) => page.Title("files.access").Back(FileLinks.Root + "?view=start");
}

/// <summary>
/// "Remove machine" / "Forget sign-in" (decision 69, 72): an own machine is removed from Files with its remembered password, a JulOS host only forgets its saved logon. It deletes a stored secret, so it is a critical step (AUTH-15): the question's button carries the purpose
/// of <see cref="RemoveMachine"/> and without it nothing changes. The explorer's menu links here; without script it works as it is.
/// </summary>
[Page(FileLinks.Root + "/machines/remove", Permissions.Session, MaxBody = 4096)]
[Budget(Calls = 3, Trips = 5, Kb = 100)]   // the person's places (machines, the JulOS mode, whether Google Drive is connected) give the name of the question: two trips more than a plain page
public sealed class RemoveMachinePage(ReadPlaces places, RemoveMachine remove) : Page
{
    private string _id = "", _name = "";

    // the name comes from the person's own places, never from the address: a link can not make the question name another machine than the one removed
    public override async ValueTask Load(PageContext c)
    {
        _id = c.Query("id") ?? "";
        // a machine that is not in the list (already gone, a JulOS row whose host left) is still removed by the service, which checks the owner; the question then names none
        var list = await c.Run(places, default);
        _name = list.Ok ? list.Value.Places.FirstOrDefault(p => p.Id == _id)?.Name ?? "" : "";
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(remove, c.Query("id") ?? "");
        return result.Ok ? PageResult.Redirect(FileLinks.Root + "?view=start", "files.machine_removed") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var julos = _id.StartsWith("h-", StringComparison.Ordinal);
        var back = FileLinks.Folder(_id);
        page.Title(julos ? "files.fx.machine_forget" : "files.fx.machine_remove").AddDialog(new ConfirmDialog(julos ? "files.fx.machine_forget" : "files.fx.machine_remove",
            [new Muted(new Say(julos ? "files.machine_forget_q" : "files.machine_remove_q", ("name", _name.Length > 100 ? _name[..100] : _name)))],
            julos ? "files.fx.machine_forget" : "files.fx.machine_remove", FileLinks.Root + "/machines/remove?id=" + Uri.EscapeDataString(_id), back, problem: Form.Problem)
        { Confirms = RemoveMachine.Purpose });
    }
}
