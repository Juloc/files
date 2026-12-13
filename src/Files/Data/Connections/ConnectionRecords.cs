using System.Text;
using System.Text.RegularExpressions;
using Base.Core;

namespace Files.Connections;

/// <summary>
/// What a person types for a machine connection (decision 64) and checks itself (SVC-01, FORM-02: every wrong field at once). <see cref="Secret"/> is the password, or the private key as text; <see cref="Passphrase"/> belongs to a key only.
/// Both go to the JulOS vault and nowhere else: never to the database, a log or the history, and <see cref="ToString"/> hides them (a record prints every member otherwise).
/// <see cref="HostId"/> is the machine of the JulOS list, null for an address typed by hand.
/// </summary>
public sealed partial record ConnectionInput(string? Name, Guid? HostId, string? Address, int? Port, string? Login, string? AuthKind, string? Secret, string? Passphrase)
{
    public const int MaxName = 60, MaxAddress = 253, MaxLogin = 64, MaxSecret = 32 * 1024, MaxPassphrase = 1024;

    public const string Password = "password", Key = "key";

    public static readonly string[] AuthKinds = [Password, Key];

    public static int DefaultPort => 22;

    // a name of a machine or an IP address (also IPv6 in brackets or bare): letters, digits and . - _ : [ ] %; never a space, a slash or an @, and not a dash first (it would read as an option)
    [GeneratedRegex(@"^[A-Za-z0-9_\[\]:%.][A-Za-z0-9_\[\]:%.\-]*$")]
    private static partial Regex AddressPattern();

    /// <summary>Is this a usable address of a machine (a name or an IP address, no space, slash or @, no dash first)? For a host name that comes from outside (the JulOS list).</summary>
    public static bool ValidAddress(string? address) => !string.IsNullOrEmpty(address) && address.Length <= MaxAddress && AddressPattern().IsMatch(address);

    /// <summary>The checked and trimmed values, or the error that names every wrong field. <paramref name="secretRequired"/>: a new connection needs its password or key, a change keeps the stored one when none is given.</summary>
    public Error? Check(bool secretRequired) => Parse(secretRequired).Error;

    /// <summary>The clean values (trimmed, the port 22 when none is given) with the error; use the values only when the error is null.</summary>
    public (Error? Error, string Name, string Address, int Port, string Login, string AuthKind, string? Secret, string? Passphrase) Parse(bool secretRequired)
    {
        var v = new Validator();
        var name = v.Text("name", Name, MaxName);
        var address = v.Text("address", Address, MaxAddress);
        if (address.Length > 0 && !AddressPattern().IsMatch(address)) v.Fail("address", Validator.NotValid);
        var port = Port is null ? DefaultPort : v.Int("port", Port, 1, 65535);
        var login = v.Text("login", Login, MaxLogin);
        if (login.StartsWith('-')) v.Fail("login", Validator.NotValid);
        var kind = v.OneOf("auth_kind", AuthKind, AuthKinds);
        string? secret = string.IsNullOrEmpty(Secret) ? null : Secret;
        if (secret is null) { if (secretRequired) v.Fail("secret", Validator.Required); }
        else if (Encoding.UTF8.GetByteCount(secret) > MaxSecret) v.Fail("secret", Validator.TooLong);
        else if (kind == Key && !secret.Contains("-----BEGIN ", StringComparison.Ordinal)) v.Fail("secret", Validator.NotValid);
        else if (kind == Password && secret.Any(char.IsControl)) v.Fail("secret", Validator.NotValid);
        string? passphrase = string.IsNullOrEmpty(Passphrase) ? null : Passphrase;
        if (passphrase is not null && (kind != Key || passphrase.Length > MaxPassphrase)) v.Fail("passphrase", Validator.NotValid);
        return (v.Error, name, address, port, login, kind, secret, passphrase);
    }

    private bool PrintMembers(StringBuilder b)
    {
        b.Append("Name = ").Append(Name).Append(", Address = ").Append(Address).Append(", Port = ").Append(Port).Append(", Login = ").Append(Login).Append(", AuthKind = ").Append(AuthKind).Append(", Secret = ***");
        return true;
    }
}

/// <summary>
/// A machine a person adds without JulOS (decision 69): its address and the name they give it, nothing else. The port is 22; the user name and the password are asked for at the first opening. The address is checked as for <see cref="ConnectionInput"/>.
/// </summary>
public sealed record MachineInput(string? Address, string? Name)
{
    public const int MaxName = 60;

    /// <summary>The clean values with the error that names every wrong field; use the values only when the error is null.</summary>
    public (Error? Error, string Address, string Name) Parse()
    {
        var v = new Validator();
        var name = v.Text("name", Name, MaxName);
        var address = v.Text("address", Address, ConnectionInput.MaxAddress);
        if (address.Length > 0 && !ConnectionInput.ValidAddress(address)) v.Fail("address", Validator.NotValid);
        return (v.Error, address, name);
    }
}

/// <summary>Whether the person's machines are JulOS's hosts (<see cref="Julos"/>: JulOS mode, no typed form) or their own added machines.</summary>
public sealed record MachineMode(bool Julos);

/// <summary>The input of a change: which connection and the new values. No secret in <see cref="Data"/> keeps the stored one (only a change of the kind needs a new one); a changed address or port forgets the confirmed host key.</summary>
public sealed record ChangeConnectionInput(string? Id, ConnectionInput Data);

/// <summary>A connection as the person sees it: no secret, ever (it is in the vault). <see cref="HostKeyFingerprint"/> is null until the person confirmed the key of the machine.</summary>
public sealed record ConnectionView(Guid Id, string Name, Guid? HostId, string Address, int Port, string Login, string AuthKind, string? HostKeyAlgorithm, string? HostKeyFingerprint, DateTimeOffset Created, DateTimeOffset Changed);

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
