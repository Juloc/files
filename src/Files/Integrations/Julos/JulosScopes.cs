namespace Files.Julos;

/// <summary>The rights Files asks JulOS for besides the built-in ones (decision 64): the list of the person's machines and the vault that holds the secrets of their connections. The one list the app's definition and the checks share.</summary>
public static class JulosScopes
{
    public const string Hosts = "hosts", Vault = "vault";

    public static readonly string[] All = [Hosts, Vault];
}
