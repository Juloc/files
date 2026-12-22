using Base.Core;
using Base.Data;
using Base.Service;

namespace Files.Explorer;

/// <summary>The folders the person pinned in the tree of the explorer, in the order they were pinned (decision 16). Only the person's own rows are read (DATA-03).</summary>
[Tool]
public sealed class ReadPins(PlaceAccess access) : Service<None, IReadOnlyList<PinView>>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session) { ForeignText = true };

    protected override async ValueTask<Result<IReadOnlyList<PinView>>> Run(Call<None> c)
    {
        var released = await access.ReleasedAsync(c.Caller, c.Ct);
        if (released is { Any: false }) return FileErrors.Of("not_released");
        var pins = await c.Sql.QueryAsync("select place_id, path from files_pins where user_id = $1 order by added_at, path", static r => new PinView(r.GetString(0), r.GetString(1)), c.Ct, c.UserId);
        return released is null ? pins : pins.Where(p => released.Covers(p.Place, p.Path)).ToList();
    }
}

/// <summary>Pins or unpins one folder. A pin is a bookmark, not a right: opening the folder checks the place and the path again, so a pin never gives access to anything. At most 200 pins per person.</summary>
[NoTool("the AI's tool is Files.Tools.SetPin, which takes only released folders and can be undone (decision 92)")]
public sealed class SetPin : Service<PinInput, None>
{
    public const int MaxPins = 200;

    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override Error? Validate(PinInput input)
    {
        var v = new Validator();
        if (string.IsNullOrEmpty(input.Place) || input.Place.Length > 64) v.Fail("place", Validator.NotValid);
        if (RemotePath.Normalize(input.Path, null) is null) v.Fail("path", Validator.NotValid);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<PinInput> c) =>
        await ApplyAsync(c.Tx, c.UserId, c.In.Place!, RemotePath.Normalize(c.In.Path, null)!, c.In.Pinned, c.Ct) is { } refused ? refused : new None();

    /// <summary>Pins or unpins, for the browser and for the AI's tool (<c>Files.Tools.SetPin</c>). Null when done.</summary>
    internal static async Task<Error?> ApplyAsync(SqlTx tx, Guid user, string place, string path, bool pinned, CancellationToken ct)
    {
        if (!pinned)
        {
            await tx.ExecAsync("delete from files_pins where user_id = $1 and place_id = $2 and path = $3", ct, user, place, path);
            return null;
        }
        var count = (await tx.QueryAsync("select count(*) from files_pins where user_id = $1", static r => r.GetInt64(0), ct, user))[0];
        if (count >= MaxPins) return FileErrors.Of("too_many_pins");
        await tx.ExecAsync("insert into files_pins (user_id, place_id, path) values ($1, $2, $3) on conflict do nothing", ct, user, place, path);
        return null;
    }
}
