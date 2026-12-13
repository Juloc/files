using Base.Service;
using Files.Explorer;

namespace Files.People;

/// <summary>
/// The JSON doors of the folders of former people (decision 66), over the guard of <see cref="ExplorerDoors"/>; they hold no rule, the services do.
/// <c>GET /api/files/people/former</c> answers {people: [{id, bytes, files}]}; <c>POST .../keep</c> {id} answers {path}; <c>POST .../delete</c> {id} answers {deleted: true} (the proof is asked first, <c>stepup.needed</c>).
/// </summary>
internal static class PeopleDoors
{
    public const string List = "/api/files/people/former", Keep = "/api/files/people/former/keep", Delete = "/api/files/people/former/delete";

    public static void MapPeopleDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(List, ctx => ExplorerDoors.Get(ctx, (s, c) => ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<ListFormerPeople>(), default, ctx.RequestAborted),
            list => new { people = list.Select(p => new { id = p.Id, bytes = p.Bytes, files = p.Files }) }))).ExcludeFromDescription();
        app.MapPost(Keep, ctx => ExplorerDoors.Post<FormerPersonInput>(ctx, ExplorerDoors.SmallBody, (s, c, i) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<KeepFormerPerson>(), i, ctx.RequestAborted), k => new { path = k.Path }))).ExcludeFromDescription();
        app.MapPost(Delete, ctx => ExplorerDoors.Post<FormerPersonInput>(ctx, ExplorerDoors.SmallBody, (s, c, i) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<DeleteFormerPerson>(), i, ctx.RequestAborted), _ => new { deleted = true }))).ExcludeFromDescription();
    }
}
