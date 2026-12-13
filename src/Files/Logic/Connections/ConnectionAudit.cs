using Base.Core;
using Files.Explorer;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.Connections;

/// <summary>
/// The history lines of the connections (table <c>files_audit</c>, the same history as the explorer's): which connection (its id and name), what was done (<c>conn_add</c>, <c>conn_change</c>, <c>conn_remove</c>), the result and, on a failure, the
/// stable code. Never a password, a key, a passphrase or an address: the history shows the person that something was done, not what it was. A change writes <c>started</c> BEFORE it acts and does nothing when that cannot be written (fail-closed, as the explorer).
/// </summary>
public sealed class ConnectionAudit(FileAudit audit, ILogger<ConnectionAudit> log)
{
    public const string Add = "conn_add", Change = "conn_change", Remove = "conn_remove";

    public async Task<Error?> StartedAsync(Guid person, Guid id, string name, string action)
    {
        try { await audit.AddAsync(person, id.ToString("D"), name, action, null, "started", null, 1, CancellationToken.None); return null; }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException)
        {
            log.LogError("The history of the connections was not written ({Type}): action {Action} was not done", e.GetType().Name, action);
            return FileErrors.Of("audit_failed");
        }
    }

    public async Task DoneAsync(Guid person, Guid id, string name, string action, Error? failure)
    {
        try { await audit.AddAsync(person, id.ToString("D"), name, action, null, failure is null ? "ok" : "failed", failure?.Code.Replace("files.", ""), 1, CancellationToken.None); }
        catch (Exception e) when (e is NpgsqlException or InvalidOperationException) { log.LogError("The history of the connections could not be written ({Type}), action {Action}", e.GetType().Name, action); }
    }
}
