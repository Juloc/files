namespace Files.Drive;

/// <summary>At most two exports of Google documents per person at the same time (decision 81): each is made whole in memory, so one person cannot fill it. A third is <c>busy</c>.</summary>
public sealed class DriveExports
{
    public const int PerPerson = 2;

    private readonly Dictionary<Guid, int> _running = [];

    public bool Enter(Guid person)
    {
        lock (_running)
        {
            var n = _running.GetValueOrDefault(person);
            if (n >= PerPerson) return false;
            _running[person] = n + 1;
            return true;
        }
    }

    public void Leave(Guid person)
    {
        lock (_running)
        {
            if (_running.GetValueOrDefault(person) <= 1) _running.Remove(person);
            else _running[person]--;
        }
    }
}
