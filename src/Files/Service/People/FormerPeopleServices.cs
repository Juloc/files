using Base.Core;
using Base.Service;
using Files.Explorer;

namespace Files.People;

/// <summary>The folders of persons who no longer exist, with size and file count (decision 66). For the administrator only.</summary>
[NoTool("the administration of the folders of former people is the administrator's own (decision 66)")]
public sealed class ListFormerPeople(FormerPeople people) : Service<None, IReadOnlyList<FormerPersonView>>
{
    public override ServiceInfo Info => new(Op.Read, FilesPermissions.Admin, Area.Admin);

    protected override async ValueTask<Result<IReadOnlyList<FormerPersonView>>> Run(Call<None> c) => await people.ListAsync(c.Ct);
}

/// <summary>Keeps the folder of a former person: it moves into Shared under "Former people/&lt;short id&gt;" (decision 66). The answer is the new path inside Shared. A living person's id is refused (<c>person_alive</c>).</summary>
[NoTool("the administration of the folders of former people is the administrator's own (decision 66)")]
public sealed class KeepFormerPerson(FormerPeople people) : Service<FormerPersonInput, KeptView>
{
    public override ServiceInfo Info => new(Op.Execute, FilesPermissions.Admin, Area.Admin);

    protected override Error? Validate(FormerPersonInput i) => FormerPersonId.Check(i);

    protected override async ValueTask<Result<KeptView>> Run(Call<FormerPersonInput> c)
    {
        var r = await people.KeepAsync(c.UserId, c.In.Id, c.Caller.Language, c.Ct);
        return r.Ok ? new KeptView(r.Value) : r.Error!;
    }
}

/// <summary>Removes the folder of a former person for good (decision 66). Nothing brings it back, so it asks for the same fresh proof as a delete (AUTH-15). A living person's id is refused (<c>person_alive</c>).</summary>
[NoTool("removing for good is the administrator's own step and asks for a proof")]
public sealed class DeleteFormerPerson(FormerPeople people) : Service<FormerPersonInput, None>
{
    public override ServiceInfo Info => new(Op.Execute, FilesPermissions.Admin, Area.Admin) { StepUp = Changes.Purpose };

    protected override Error? Validate(FormerPersonInput i) => FormerPersonId.Check(i);

    protected override async ValueTask<Result<None>> Run(Call<FormerPersonInput> c) => await people.DeleteAsync(c.UserId, c.In.Id, c.Ct);
}

internal static class FormerPersonId
{
    public static Error? Check(FormerPersonInput i)
    {
        var v = new Validator();
        if (i.Id is null || i.Id.Length is not (32 or 36) || !Guid.TryParse(i.Id, out _)) v.Fail("id", Validator.NotValid);
        return v.Error;
    }
}
