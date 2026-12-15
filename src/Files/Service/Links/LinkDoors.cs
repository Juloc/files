using Base.Service;
using Files.Explorer;

namespace Files.Links;

/// <summary>
/// The JSON doors of the share links (decision 32), over the same guard and helpers as <see cref="ExplorerDoors"/>: making a link is the page <c>/files/link</c> (a step that needs a press has no JSON door, decision 72); <c>GET /api/files/links?place=&amp;path=</c> lists the live ones {id, name, place, path, created, expires, downloads} (never an address); without a path it lists ALL of the person's live links (F11), with only a place those of that place, <c>DELETE /api/files/links/{id}</c> takes one back.
/// They hold no rule: the services do. A person only ever reaches their own links.
/// // stopgap until base offers path share links (C-14).
/// </summary>
internal static class LinkDoors
{
    public static void MapLinkDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(ExplorerPaths.Links, ctx => ExplorerDoors.Get(ctx, (s, c) => ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<ListLinks>(), new LinkQuery(ExplorerDoors.Q(ctx, "place"), ExplorerDoors.Q(ctx, "path")), ctx.RequestAborted),
            list => list.Select(l => new { id = l.Id, name = RemotePath.NameOf(l.Path), place = l.Place, path = l.Path, created = l.Created, expires = l.Expires, downloads = l.Downloads })))).ExcludeFromDescription();
        app.MapDelete(ExplorerPaths.LinkOne, ctx => Delete(ctx)).ExcludeFromDescription();
    }

    private static async Task Delete(HttpContext ctx)
    {
        if (await FileDoors.EnterAsync(ctx, post: true) is not { } scope) return;
        var id = ctx.Request.RouteValues["id"]?.ToString() ?? "";
        await ExplorerDoors.Reply(ctx, scope.Run(ctx.RequestServices.GetRequiredService<DeleteLink>(), id, ctx.RequestAborted), _ => new { ok = true });
    }
}
