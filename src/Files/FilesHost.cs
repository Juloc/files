using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Settings;
using Files.Explorer;
using Files.Dav;
using Files.Computers;
using Files.Connections;
using Files.Julos;
using Files.Nas;
using Files.Links;
using Files.Trash;
using Files.Pick;
using Files.Drive;
using Files.Thumbs;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Files;

/// <summary>
/// The app's own part: its definition (id, name, roles with their permissions, migrations, settings, raw doors) and the four calls of the base, with the explorer's services. Everything else (the data sources,
/// the accounts, the door, the guard, the headers, the texts and files) is the base's.
/// </summary>
public static class FilesHost
{
    public const string AppIdValue = "files";

    public static MigrationSet Migrations => MigrationSet.FromAssembly(typeof(FilesHost).Assembly, "files");

    /// <summary>The app's definition. The roles and their permissions are the one table of SEC-03; the role "admin" holds every permission and names none.</summary>
    public static BaseAppOptions Options => new(AppIdValue, "Dateien", typeof(FilesHost).Assembly)
    {
        Migrations = [Migrations],
        Description = new Localized("Your files: browse, upload, download and preview, on this server.", "Deine Dateien: durchsuchen, hochladen, herunterladen und ansehen, auf diesem Server."),
        Icon = "folder",
        AppIcon = "files",                       // the approved picture of the app (base decision 843): the tab, the installed app and the brand
        // base's menu frame (draft 2A; the owner, 21 Dec: no bar at the top of a computer; decision 130): "Start" is the one place, the person's own places and folders stand under it (SidePlaces), the settings and the person at the foot
        Embeddable = true,                       // opens as a window of the JulOS desk (the hub frames it, SEC-01; owner 10 Dec)
        // a file manager is dense on a desktop (the owner's rule): compact rows, all of one kind as in draft 2A (no tinted second row, decision 126)
        Look = new Look(Radius.Round, Density.Compact, Elevation.Soft, Font.InterTight),
        // the colour of the app, the same as --accent-color in Assets/app.css (COLOR-01)
        AccentColor = "#f2bf62",
        // the base tags its admin-only areas (People) like ours, "Admin" after the name (decision 441)
        TagAdminAreas = true,
        // JulOS is the hub: its one connection carries the sign-in, the AI and these two rights (decisions 64 and 416): the list of machines and the vault that holds the secrets of the connections
        HubScopes = JulosScopes.All,
        OpenerPaths = [Pick.PickLinks.PickRoute, Pick.PickLinks.SaveRoute, DriveGoogle.ConnectRoute],          // the windows of a pick or save frame (the sign-in, the connect of Google) keep their opener on the way (decisions 75 and 78)
        // Google Drive, read only (decision 78): base's outside provider google with the one scope drive.readonly; the person lands on /drive/connect
        Outside = new OutsideOptions([DriveGoogle.Outside()]),
        // the three instance settings of the explorer (decision 4, OPS-03)
        Settings = [FilesSettings.MaxRule, FilesSettings.PreviewRule, FilesSettings.ReserveGbRule, FilesSettings.ReservePercentRule, .. FilesLook.Rules],
        // the widgets for the JulOS desk and a phone's home (SHELL-04, decision 122)
        Widgets =
        [
            new("recent", new Localized("Recently opened", "Zuletzt geöffnet"), WidgetSize.All, RecentWidget.Address, Permissions.Session),
            new("storage", new Localized("Storage", "Speicher"), StorageWidget.Offered, StorageWidget.Address, Permissions.Session),
        ],
        // the explorer's doors for the bytes of a file (SEC-03, SEC-07): the base's ONE list, compared by a test with what the host maps
        RawDoors = [.. ExplorerPaths.RawDoors, .. ExplorerPaths.PublicDoors, .. DavPaths.RawDoors],
        // the drive (docs/DRIVE.md): a key of this kind opens /dav and nothing else
        TokenScopes = [DavPaths.Key],
        // the menu: the explorer, and the settings at the foot (and in the person menu)
        Places =
        [
            new("/files", "files.fx.nav_start", "home", Permissions.Session),
            new("/settings", "settings.title", "sliders", Permissions.Session, Foot: true),
            // the drive: every person connects their own computers (docs/DRIVE.md)
            new(ComputersPage.Route, "files.computers.title", "laptop", Permissions.Session, SettingsGroup: "settings.group.person", SubKey: "files.computers.sub"),
            // the settings areas sit in base's two groups (decision 488): Personal first (the history), then Administration (the explorer's own settings, People)
            new("/files/history", "files.history", "list", Permissions.Session, SettingsGroup: "settings.group.person", SubKey: "files.history_sub"),
            new("/files/ai", "files.ai.title", "bot", Permissions.Session, SettingsGroup: "settings.group.person", SubKey: "files.ai.sub"),
            new(DriveGoogle.ConnectRoute, "files.drive.title", "cloud", Permissions.Session, SettingsGroup: "settings.group.person", SubKey: "files.drive.sub"),
            new("/files/settings", "files.area_files", "folder", FilesPermissions.Admin, SettingsGroup: "settings.group.system", SubKey: "files.area_files_sub") { TagKey = "shell.tag_admin" },
            new("/people", "people.title", Ic.User, BasePermissions.People, SettingsGroup: "settings.group.system", SubKey: "files.people_sub") { TagKey = "shell.tag_admin" },
        ],
        Roles =
        [
            new(Roles.Admin, new Localized("Administrator", "Administration")),
            new("member", new Localized("Member", "Mitglied")),
        ],
        // other apps connect to this one (CONTRACT-03, decision 74): files.pick reads files a person chose in the embedded pick page, files.save writes one file where a person chose in the embedded save page
        Connect = new ConnectOptions
        {
            Scopes = [new(PickScopes.Pick, "connect.scope.files_pick"), new(PickScopes.Save, "connect.scope.files_save")],
        },
        // the door of the connected apps: redeem a ticket, put the bytes of a file into a slot (the key and its scope are checked by the door, decision 74)
        Doors = [PickDoor.Door],
    };

    /// <summary>
    /// Makes the app. The connection string comes from the setting BASE_DB. <paramref name="configure"/> lets a test change the host (for example the test server); <paramref name="options"/> lets it
    /// change the app's definition (a place of the menu that only some roles may open).
    /// </summary>
    public static WebApplication Build(string[] args, Action<WebApplicationBuilder>? configure = null, Func<BaseAppOptions, BaseAppOptions>? options = null)
    {
        var builder = WebApplication.CreateSlimBuilder(args);
        configure?.Invoke(builder);
        var definition = options is null ? Options : options(Options);
        builder.AddBase(definition);
        AddFiles(builder.Services, builder.Configuration);
        var app = builder.Build();
        app.UseBase();
        app.MapBase();
        app.MapDavDoor();              // /dav, the drive over WebDAV (docs/DRIVE.md)
        app.MapClientScripts();        // GET /clients/linux.sh, the script that sets a computer up
        app.MapComputerDoors();        // POST /clients/connect and /clients/connect/ask, connecting a computer with one tap
        app.MapFileDoors();            // the explorer's upload, download and preview (ExplorerPaths.RawDoors)
        app.MapExplorerDoors();        // the JSON doors of the explorer's script, over the same services
        app.MapThumbDoor();            // GET /api/files/thumb (decision 31)
        app.MapNasDoors();             // the NAS wake: its state while the question is open, the renewal of the lease (decision 71)
        app.MapMachineDoors();          // add, remove and the mode of the machines (decision 69)
        app.MapTrashDoors();           // the JSON doors of the recycle bin (decision 47)
        app.MapLinkDoors();            // the JSON doors of the share links (decision 32)
        app.MapPickDoor();             // POST /api/files/v1/pick/redeem and PUT /api/files/v1/save/{slot} for connected apps (decision 74)
        app.MapShareDoors();           // GET /s/{token}/file, the bytes of a share link for a stranger; the page /s/{token} is a Page
        return app;
    }

    /// <summary>
    /// The explorer (decisions 1 to 11): the app's own places (<c>shared</c> and <c>people/&lt;id&gt;</c> in the data folder, made when missing, decisions 11 and 15), the settings, the history, the jobs and the one seam to the machines
    /// (<see cref="IHostFiles"/>: <see cref="SftpHostFiles"/> when an <see cref="IFileConnections"/> is registered, else no machine places; a test registers its own first).
    /// </summary>
    private static void AddFiles(IServiceCollection services, IConfiguration cfg)
    {
        services.AddSingleton(new LocalRoots(cfg["BASE_DATA"] ?? "data"));
        services.AddSingleton<FilesSettings>();
        services.TryAddSingleton<IDiskSpace, DiskSpace>();          // TryAdd, so a test puts a full disk in before
        services.AddSingleton<DiskReserve>();
        services.TryAddSingleton(new DavLimits());          // what one request of the drive may cost; TryAdd, so a test lowers it
        services.AddSingleton(sp => new DavLocks(sp.GetService<TimeProvider>() ?? TimeProvider.System));          // the locks of the drive, in memory
        services.AddSingleton<DavFolders>();          // the names of the two folders of the drive, from the app's texts
        services.TryAddSingleton(new InboxTimes());          // TryAdd, so a test shortens the wait
        services.AddSingleton<InboxStore>();
        services.AddSingleton<InboxNames>();
        services.AddSingleton<InboxNotice>();
        services.AddSingleton<ComputerNotice>();
        services.AddSingleton<FileAudit>();
        services.AddSingleton(sp => new LastDelete(sp.GetService<TimeProvider>() ?? TimeProvider.System));       // the ids of a person's last delete, for "Undo" on the next page
        services.AddSingleton<UsageCache>();         // what one machine's usage door answered lately, 60 s (decision 69)
        services.AddSingleton<FolderSize>();         // the used bytes of the own places for the start page (decision 65)
        services.AddSingleton<JobNotice>();
        services.AddSingleton(static sp => new FileJobs(sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<JobNotice>().TellAsync, sp.GetRequiredService<JobNotice>().WatchAsync));          // a job shows on every page while it runs, a large one tells that it ended (decisions 124 and 126)
        services.AddSingleton<RootTickets>();
        services.AddSingleton<ZipOrders>();
        Base.Ocr.OcrServices.AddBaseOcr(services);          // the text of a PDF or a picture for the AI (decision 123); the engine is loaded with the first scan and released when idle
        services.AddSingleton<Files.Documents.DocumentReads>();
        services.AddSingleton<Base.Accounts.IPersonDeleting, FormerPeople>();          // what becomes of the files of a deleted person (decision 121)
        services.AddSingleton<Base.Accounts.IAccessEnding, FilesAccessEnding>();          // links, tickets and running jobs end with the access (C-32)
        services.AddSingleton<LinkEnder>();           // ends the share links of what is removed or replaced (decision 32)
        services.AddSingleton<AiReleases>();          // what a person has released for the AI (decision 93)
        services.AddSingleton<Files.Tools.AiMarks>();          // the fingerprints of what an AI's copy or move made (decision 98)
        services.AddSingleton<PlaceAccess>();
        services.AddSingleton<PickApps>();            // the connected app behind a pick or save window (decision 74)
        services.TryAddSingleton(s => new DriveApi(new GoogleApiOffHandler(s.GetRequiredService<GoogleApiState>(), DriveApi.Network())));          // Google Drive, read only (decision 78); TryAdd, so a test puts a fake Drive in before
        services.AddSingleton(sp => new DriveCache(sp.GetService<TimeProvider>()));       // its folders for 60 s, in memory, per person
        services.AddSingleton<DriveExports>();        // at most two exports of Google documents per person at once
        services.TryAddSingleton(new PickLimits());   // how long a redeem may take to open a file before it uses the ticket; TryAdd, so a test shortens it
        services.AddSingleton<DrivePlace>();          // the place "Google Drive" of a person who connected
        services.AddSingleton<Files.Trash.TrashBin>();          // the recycle bin (decision 47)
        services.AddHostedService<Files.Trash.TrashSweeper>();
        services.AddHostedService<Files.Thumbs.ThumbSweeper>();
        services.AddSingleton(sp => new Files.Thumbs.ThumbCache(cfg["BASE_DATA"] ?? "data", sp.GetRequiredService<ILogger<Files.Thumbs.ThumbCache>>(), sp.GetService<TimeProvider>()));       // the thumbnails by path (decision 31)
        // JulOS (decision 64): the list of machines and the vault of the secrets; TryAdd, so a test puts JulOS in memory before. No redirect is followed: the key goes only to the address of the connection.
        services.AddHttpClient(JulosClient.ClientName).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { AllowAutoRedirect = false, ConnectTimeout = TimeSpan.FromSeconds(5) });
        services.TryAddSingleton<IJulosDoors, JulosClient>();
        services.TryAddSingleton<IJulosLink, JulosLink>();
        // the NAS app (decision 71): its state, the wake after a click and the renewal of the lease; no redirect is followed. TryAdd, so a test puts a fake NAS in before.
        services.AddHttpClient(Files.Nas.NasClient.ClientName).ConfigurePrimaryHttpMessageHandler(Files.Nas.NasClient.CreateHandler);
        services.TryAddSingleton<Files.Nas.INasDoors, Files.Nas.NasClient>();
        services.TryAddSingleton<Files.Nas.INasLink, Files.Nas.NasLink>();
        services.AddSingleton<Files.Nas.NasPlaces>();
        services.AddSingleton<Files.Nas.NasWakes>();
        services.AddSingleton<ConnectionVault>();        // the secrets of the connections in the vault
        services.AddSingleton<ConnectionAudit>();
        services.AddSingleton<SealedSecrets>();          // the remembered password of an own machine, sealed (no JulOS, decision 69)
        services.AddSingleton<ReadConnectionSecret>();   // for the SFTP engine only: no service, no door, no tool
        services.TryAddSingleton<IFileConnections, VaultFileConnections>();   // the connections of the vault for the SFTP engine (decision 64); a test may register its own first
        // the machines (decisions 7, 64, 67): with a vault behind IFileConnections the SFTP engine, else no machine places (a test registers its own IHostFiles first)
        services.TryAddSingleton<IHostFiles>(sp => sp.GetService<IFileConnections>() is { } connections
            ? new SftpHostFiles(connections, sp.GetRequiredService<ILogger<SftpHostFiles>>(), sp.GetService<TimeProvider>())
            : new NoHostFiles());
    }

    /// <summary>Brings the schema up to date, writes the setup code to the log while there is no account, then starts.</summary>
    public static async Task StartAsync(WebApplication app)
    {
        await app.StartBaseAsync();
        await app.StartAsync();
    }
}

public static class FilesProgram
{
    public static async Task Main(string[] args)
    {
        // two helpers for scripts/measure.sh, throwaway data only: a person with a real password hash and known one-time codes, and the code of the moment for a made-up secret
        if (args is ["seed-person", var name, var password, var secret, var recoveryPrefix, var count]) { await FilesTools.SeedPersonAsync(name, password, secret, recoveryPrefix, int.Parse(count)); return; }
        if (args is ["code", var key]) { Console.WriteLine(FilesTools.CodeNow(key)); return; }

        var app = FilesHost.Build(args);
        await FilesHost.StartAsync(app);
        await app.WaitForShutdownAsync();
    }
}

/// <summary>
/// What scripts/measure.sh needs to sign in for real: a person whose password is hashed by the base's own hasher, a made-up authenticator secret, and many one-time recovery
/// codes (a code of the app works once per 30 seconds, so a measurement of twenty sign-ins could not use it). Never a real person: the values come from the script.
/// </summary>
internal static class FilesTools
{
    public static async Task SeedPersonAsync(string name, string password, string secret, string recoveryPrefix, int count)
    {
        var app = FilesHost.Build([]);
        await app.StartBaseAsync();
        var users = app.Services.GetRequiredService<UserStore>();
        var hasher = app.Services.GetRequiredService<PasswordHasher>();
        var codes = Enumerable.Range(1, count).Select(i => RecoveryCodes.Hash($"{recoveryPrefix}-{i:0000}"));
        await users.CreateAsync(name, await hasher.HashAsync(password), secret, confirmed: true, codes, [Roles.Admin], replacePending: false);
    }

    public static string CodeNow(string secret) => Totp.Hotp(Base32.Decode(secret), TimeProvider.System.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
}
