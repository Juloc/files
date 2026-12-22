using Base.Core;
using Base.Service;
using Files.Explorer;

namespace Files.Tools;

/// <summary>
/// The places as the AI sees them (decision 93): of a place with nothing released only its name and "not released"; of the others the id, the state and the released folders. Nothing else of a place is told, and nothing is asked of a machine or woken.
/// </summary>
[Tool(Main = true)]
public sealed class ReadPlaces(PlaceAccess access, Files.Nas.NasPlaces nas) : Service<None, AiPlaces>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { ForeignText = true, ReadsOnly = true };

    protected override async ValueTask<Result<AiPlaces>> Run(Call<None> c)
    {
        var places = await nas.MarkAsync(c.UserId, await access.PlacesAsync(c.UserId, c.Ct), c.Ct);
        var set = await access.ReleasedAsync(c.Caller, c.Ct);
        var list = places.Select(p => set is null || set.On(p.Id)
            ? new AiPlace(p.Name, true, p.Id, p.Nas ? true : null, p.Nas ? p.Asleep : null, set?.Folders(p.Id), FilePlaces.IsReadOnly(p.Id) ? true : null)
            : new AiPlace(p.Name, false)).ToList();
        return new AiPlaces(list, "A place that is not released cannot be read or changed. Only the person releases it, in Files: the menu of the folder or place, \"Release for the AI\".");
    }
}
