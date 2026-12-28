namespace Files.Dav;

/// <summary>The names of the inbox that are being written right now, so two files of the same name that arrive together get two numbers. In memory.</summary>
public sealed class InboxNames
{
    private readonly HashSet<(Guid, string)> _taken = [];

    public bool Take(Guid person, string name)
    {
        lock (_taken) return _taken.Add((person, name));
    }

    public void Free(Guid person, string name)
    {
        lock (_taken) _taken.Remove((person, name));
    }
}
