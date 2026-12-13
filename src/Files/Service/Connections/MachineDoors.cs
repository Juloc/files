using Base.Service;
using Files.Explorer;

namespace Files.Connections;

/// <summary>
/// The JSON doors of the machines (decision 69), over the guard and helpers of <see cref="ExplorerDoors"/>; they hold no rule, the services do. <c>GET /api/files/machines/mode</c> answers {julos}; <c>POST /api/files/machines</c> {address, name} adds an own machine
/// (refused with <c>julos_mode</c> when JulOS decides) and answers {id, name}; <c>POST /api/files/machines/remove</c> {id} removes one (the row id, or the place id of a JulOS host to forget its saved logon) and answers {ok}. Both posts ask for the proof first.
/// </summary>
internal static class MachineDoors
{
    private sealed record MachineId(string? Id);

    public static void MapMachineDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(ExplorerPaths.MachineMode, ctx => ExplorerDoors.Get(ctx, (s, c) => ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<ReadMachineMode>(), default, ctx.RequestAborted), m => new { julos = m.Julos }))).ExcludeFromDescription();
        app.MapPost(ExplorerPaths.Machines, ctx => ExplorerDoors.Post<MachineInput>(ctx, ExplorerDoors.SmallBody, (s, c, i) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<AddMachine>(), i, ctx.RequestAborted), m => new { id = m.Id.ToString("D"), name = m.Name }))).ExcludeFromDescription();
        app.MapPost(ExplorerPaths.MachineRemove, ctx => ExplorerDoors.Post<MachineId>(ctx, ExplorerDoors.SmallBody, (s, c, i) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<RemoveMachine>(), i.Id ?? "", ctx.RequestAborted), _ => new { ok = true }))).ExcludeFromDescription();
    }
}
