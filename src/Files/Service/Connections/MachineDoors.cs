using Base.Service;
using Files.Explorer;

namespace Files.Connections;

/// <summary>
/// The JSON doors of the machines (decision 69), over the guard and helpers of <see cref="ExplorerDoors"/>; they hold no rule, the services do. <c>GET /api/files/machines/mode</c> answers {julos}; <c>POST /api/files/machines</c> {address, name} adds an own machine
/// and answers {id, name}; Removing one is the page /files/machines/remove (a critical step with a press, decision 72).
/// </summary>
internal static class MachineDoors
{
    public static void MapMachineDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(ExplorerPaths.MachineMode, ctx => ExplorerDoors.Get(ctx, (s, c) => ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<ReadMachineMode>(), default, ctx.RequestAborted), m => new { julos = m.Julos }))).ExcludeFromDescription();
        app.MapPost(ExplorerPaths.Machines, ctx => ExplorerDoors.Post<MachineInput>(ctx, ExplorerDoors.SmallBody, (s, c, i) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<AddMachine>(), i, ctx.RequestAborted), m => new { id = m.Id.ToString("D"), name = m.Name }))).ExcludeFromDescription();
        app.MapPost(ExplorerPaths.MachineAccess, ctx => ExplorerDoors.Post<MachineAccessInput>(ctx, ExplorerDoors.SmallBody, (s, c, i) =>
            ExplorerDoors.Reply(ctx, s.Run(c.GetRequiredService<SetMachineAccess>(), i, ctx.RequestAborted), _ => new { i.ReadOnly }))).ExcludeFromDescription();
    }
}
