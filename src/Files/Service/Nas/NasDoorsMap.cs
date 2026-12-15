using System.Text.Json;
using Base.Core;
using Files.Explorer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;

namespace Files.Nas;

/// <summary>The two JSON doors of the NAS wake (decision 71), over the same services as the page and with the same guard as the explorer's doors (<see cref="ExplorerDoors"/>: a GET comes from this site, a POST carries the own Origin and <c>X-Base: 1</c>, then the session).</summary>
internal static class NasDoorsMap
{
    public static void MapNasDoors(this IEndpointRouteBuilder app)
    {
        // the status door is what WakeAsk polls: {state: waking|ready|error, step, readyInSeconds, error?}; a failure is a state of its own, with the code the page has a text for
        app.MapGet(ExplorerPaths.NasStatus, ctx => ExplorerDoors.Get(ctx, async (s, c) =>
        {
            var result = await s.Run(c.GetRequiredService<ReadNasWake>(), ExplorerDoors.Q(ctx, "place"), ctx.RequestAborted);
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers.CacheControl = "no-store";
            object body;
            if (!result.Ok) body = new { state = "error", step = "sent", readyInSeconds = 0, error = result.Error!.Code };
            else
            {
                var (state, error) = result.Value.DoorState;
                body = new { state, step = result.Value.Step, readyInSeconds = result.Value.ReadyInSeconds, error = error is null ? null : "files." + error };
            }
            await ctx.Response.WriteAsync(JsonSerializer.Serialize(body, JsonSerializerOptions.Web));
        })).ExcludeFromDescription();
        app.MapPost(ExplorerPaths.NasRenew, ctx => ExplorerDoors.Post<RenewInput>(ctx, 256, (s, c, _) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<RenewNas>(), default, ctx.RequestAborted), renewed => new { renewed }))).ExcludeFromDescription();
    }

    public sealed record RenewInput();
}
