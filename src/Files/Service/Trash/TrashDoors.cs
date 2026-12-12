using Base.Service;
using Files.Explorer;

namespace Files.Trash;

/// <summary>
/// The JSON doors of the recycle bin (decision 47), over the guard and helpers of <see cref="ExplorerDoors"/>; they hold no rule, the services do.
/// <c>GET /api/files/trash?place=mine|shared</c> answers {place, items: [{id, name, path, dir, size, deleted, purge}]}; <c>POST /api/files/trash/restore</c> {ids} answers {restored: [{id, place, path}], missing, error} (error: the code of a failure after some items came back, else null);
/// <c>POST /api/files/trash/delete</c> {ids} or {place, all: true} removes for good (the proof is asked first, <c>stepup.needed</c>) and answers {deleted}.
/// </summary>
internal static class TrashDoors
{
    public static void MapTrashDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(ExplorerPaths.Trash, ctx => ExplorerDoors.Get(ctx, (s, c) => ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<ListTrash>(), new TrashQuery(ExplorerDoors.Q(ctx, "place")), ctx.RequestAborted),
            list => new { place = ExplorerDoors.Q(ctx, "place"), items = list.Select(t => new { id = t.Id, name = t.Name, path = t.Path, dir = t.IsDir, size = t.Size, deleted = t.Deleted, purge = t.Purge }) }))).ExcludeFromDescription();
        app.MapPost(ExplorerPaths.TrashRestore, ctx => ExplorerDoors.Post<TrashIds>(ctx, ExplorerDoors.SmallBody, (s, c, i) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<RestoreTrash>(), i, ctx.RequestAborted),
                r => new { restored = r.Restored.Select(x => new { id = x.Id, place = x.Place, path = x.Path }), missing = r.Missing, error = r.Error }))).ExcludeFromDescription();
        app.MapPost(ExplorerPaths.TrashDelete, ctx => ExplorerDoors.Post<TrashPurge>(ctx, ExplorerDoors.SmallBody, (s, c, i) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<DeleteForever>(), i, ctx.RequestAborted), n => new { deleted = n }))).ExcludeFromDescription();
    }
}
