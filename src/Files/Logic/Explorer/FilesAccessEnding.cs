using Base.Accounts;
using Base.Data;

namespace Files.Explorer;

/// <summary>
/// What only Files holds of a person whose access ends (AUTH-14, C-32): their share links, the tickets and slots another app still holds from their choice, a computer they allowed that has not fetched its key, and the copies
/// and moves that run for them. The keys of computers and of connected apps are the base's and end there. The files stay.
/// </summary>
public sealed class FilesAccessEnding(FileJobs jobs) : IAccessEnding
{
    public async Task EndAsync(SqlTx tx, Guid person, CancellationToken ct)
    {
        await tx.ExecAsync("delete from files_links where user_id = $1", ct, person);
        await tx.ExecAsync("delete from files_pick_tickets where user_id = $1", ct, person);
        await tx.ExecAsync("delete from files_save_slots where user_id = $1", ct, person);
        await tx.ExecAsync("update files_computer_requests set state = 'denied' where user_id = $1 and state = 'allowed'", ct, person);
        foreach (var job in jobs.Running(person)) jobs.Cancel(person, job.Id);
    }
}
