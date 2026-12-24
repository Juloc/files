using System.Text.RegularExpressions;
using Base.Core;

namespace Files.Connections;

/// <summary>
/// What is fixed for a machine connection (decision 64): the kinds of secret in the vault, the port, and what a usable address is. The form that once checked a whole connection is gone (decision 69); <see cref="MachineInput"/> checks an added machine.
/// </summary>
public static partial class ConnectionInput
{
    public const int MaxAddress = 253;

    public const string Password = "password", Key = "key";

    public static int DefaultPort => 22;

    // a name of a machine or an IP address (also IPv6 in brackets or bare): letters, digits and . - _ : [ ] %; never a space, a slash or an @, and not a dash first (it would read as an option)
    [GeneratedRegex(@"^[A-Za-z0-9_\[\]:%.][A-Za-z0-9_\[\]:%.\-]*$")]
    private static partial Regex AddressPattern();

    /// <summary>Is this a usable address of a machine (a name or an IP address, no space, slash or @, no dash first)? For a typed address and for a host name that comes from outside (the JulOS list).</summary>
    public static bool ValidAddress(string? address) => !string.IsNullOrEmpty(address) && address.Length <= MaxAddress && AddressPattern().IsMatch(address);
}

/// <summary>
/// A machine a person adds by hand (decision 69; beside JulOS's own list since decision 137): its address and the name they give it, nothing else. The port is 22 unless the address ends in one (<c>nas.local:2222</c>, <c>192.0.2.20:2222</c>, <c>[2001:db8::1]:2222</c>);
/// the user name and the password are asked for at the first opening. The address is checked as for <see cref="ConnectionInput"/>.
/// </summary>
public sealed record MachineInput(string? Address, string? Name)
{
    public const int MaxName = 60;

    /// <summary>The clean values with the error that names every wrong field; use the values only when the error is null.</summary>
    public (Error? Error, string Address, string Name, int Port) Parse()
    {
        var v = new Validator();
        var name = v.Text("name", Name, MaxName);
        var typed = v.Text("address", Address, ConnectionInput.MaxAddress);
        var (address, port) = SplitPort(typed);
        if (typed.Length > 0 && (port is null || !ConnectionInput.ValidAddress(address))) v.Fail("address", Validator.NotValid);
        return (v.Error, address, name, port ?? ConnectionInput.DefaultPort);
    }

    /// <summary>The host and the port of a typed address: <c>host:port</c> and <c>[v6]:port</c> carry one, a bare name, IPv4 or IPv6 address does not (port 22).
    /// A port outside 1..65535 or not made of digits gives null, so the address is refused instead of being opened on another port than the one typed.</summary>
    public static (string Host, int? Port) SplitPort(string address)
    {
        if (address.StartsWith('[') && address.LastIndexOf("]:", StringComparison.Ordinal) is var close and > 0)
            return (address[1..close], PortOf(address[(close + 2)..]));
        if (address.StartsWith('[') && address.EndsWith(']')) return (address[1..^1], ConnectionInput.DefaultPort);
        if (address.Count(ch => ch == ':') != 1) return (address, ConnectionInput.DefaultPort);   // a name, IPv4, or a bare IPv6 address
        var colon = address.IndexOf(':');
        return (address[..colon], PortOf(address[(colon + 1)..]));
    }

    private static int? PortOf(string text) => text.Length is > 0 and <= 5 && text.All(char.IsAsciiDigit) && int.Parse(text) is var p and >= 1 and <= 65535 ? p : null;
}

/// <summary>Whether the person's machines are JulOS's hosts (<see cref="Julos"/>: JulOS mode); machines they added by hand stand beside them in either mode (decision 137).</summary>
public sealed record MachineMode(bool Julos);

/// <summary>A connection as the person sees it: no secret, ever (it is in the vault, or sealed in the row of an own machine). <see cref="HostKeyFingerprint"/> is null until the person confirmed the key of the machine.</summary>
public sealed record ConnectionView(Guid Id, string Name, Guid? HostId, string Address, int Port, string Login, string AuthKind, string? HostKeyAlgorithm, string? HostKeyFingerprint, DateTimeOffset Created, DateTimeOffset Changed, bool AddressTyped = false, bool ReadOnly = false);

/// <summary>What Files may do at a machine (decision 139): the place id of the explorer and whether only reading is left.</summary>
public sealed record MachineAccessInput(string? Id, bool ReadOnly);

/// <summary>The password or the key of a connection, as the vault holds it. For one logon of the engine only: never stored, never logged, <see cref="ToString"/> shows no part of it.</summary>
public sealed class ConnectionSecret(string kind, string secret, string? passphrase)
{
    public string Kind { get; } = kind;

    public string Secret { get; } = secret;

    public string? Passphrase { get; } = passphrase;

    public override string ToString() => $"ConnectionSecret({Kind})";
}

/// <summary>What the engine needs for one logon: the connection and its secret. Made only by <c>ReadConnectionSecret</c>.</summary>
public sealed record OpenedConnection(ConnectionView Connection, ConnectionSecret Secret);
