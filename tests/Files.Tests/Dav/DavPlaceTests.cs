using Base.Accounts;
using Base.Core;
using Base.Service;
using Files.Explorer;
using Files.Links;
using Files.Pick;
using Files.Thumbs;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Dav;

/// <summary>A drive key reaches My files and Shared, whatever service a later door would call with it.</summary>
public sealed class DavPlaceTests
{
    private const string Other = "host1";

    private static async Task<(bool Ok, string Code)> Call<TIn, TOut>(Service<TIn, TOut> service, AsyncServiceScope scope, TIn input)
    {
        var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
        var result = await request.Run(service, input, CancellationToken.None);
        return (result.Ok, result.Ok ? "" : result.Error!.Code);
    }

    [Fact]
    public async Task No_service_opens_another_place_for_a_drive_key()
    {
        await using var k = await DavKit.StartAsync();
        k.H.HostFile(Other, "a.txt", "theirs");
        k.H.MineFile(k.PersonA, "a.txt", "mine");
        var opened = 0;
        k.H.Hosts.Opening = () => Interlocked.Increment(ref opened);

        async Task Refused<TService, TIn, TOut>(TIn input) where TService : Service<TIn, TOut>
        {
            await using var scope = k.H.Kit.App.Services.CreateAsyncScope();
            var request = scope.ServiceProvider.GetRequiredService<RequestScope>();
            request.Enter();
            request.UseCaller(new Base.Service.Caller(k.PersonA, "admin", "Files Admin", "en", "auto", null, Guid.NewGuid(), "", false, Via: Via.Token, Client: "pc") { TokenScope = "drive" });
            var (ok, _) = await Call(ActivatorUtilities.GetServiceOrCreateInstance<TService>(scope.ServiceProvider), scope, input);
            Assert.False(ok, typeof(TService).Name);
            Assert.True(opened == 0, typeof(TService).Name + " opened the other place");
        }

        await Refused<ListFolder, ListInput, FolderView>(new(Other, "/"));
        await Refused<OpenFolder, OpenInput, FolderView>(new(Other, "/"));
        await Refused<ReadEntry, FileInput, EntryView>(new(Other, "/a.txt"));
        await Refused<SearchFiles, SearchInput, SearchView>(new(Other, "/", "a"));
        await Refused<ReadFileText, FileInput, TextView>(new(Other, "/a.txt"));
        await Refused<OpenDownload, FileInput, OpenedFile>(new(Other, "/a.txt"));
        await Refused<OpenPreview, FileInput, OpenedFile>(new(Other, "/a.txt"));
        await Refused<PrepareZip, ZipInput, ZipReady>(new(Other, ["/a.txt"]));
        await Refused<OpenThumb, ThumbInput, ThumbResult>(new(Other, "/a.txt", null));
        await Refused<ReadTaken, CopyInput, TakenView>(new(Other, ["/a.txt"], "mine", "/", false, false));
        await Refused<ReadTaken, CopyInput, TakenView>(new("mine", ["/a.txt"], Other, "/", false, false));
        await Refused<SaveText, SaveTextInput, UploadedView>(new(Other, "/a.txt", "changed", 6));
        await Refused<UploadFile, UploadInput, UploadedView>(new(Other, "/", "n.txt", false, new MemoryStream([1]), 1));
        await Refused<MakeFolder, MakeFolderInput, string>(new(Other, "/", "n"));
        await Refused<RenameEntry, RenameInput, string>(new(Other, "/a.txt", "b.txt", false));
        await Refused<DeleteEntries, DeleteInput, Files.Trash.DeleteStarted>(new(Other, ["/a.txt"], true));
        await Refused<CopyEntries, CopyInput, Guid>(new(Other, ["/a.txt"], "mine", "/", false, false));
        await Refused<CopyEntries, CopyInput, Guid>(new("mine", ["/a.txt"], Other, "/", false, false));
        await Refused<MakeSlot, SlotInput, string>(new("app", Other, "/", null, "n.txt", null, null, 1));
        await Refused<GivePick, GiveInput, IReadOnlyList<PickedFile>>(new("app", Other, ["/a.txt"], null, false));
        Assert.Equal("theirs", File.ReadAllText(k.H.HostPath(Other, "a.txt")));
    }

    /// <summary>The one opening that asks no caller is for a door that has none (a stranger with a share link, a connected app with its ticket): nobody else may use it.</summary>
    [Fact]
    public void Opening_a_place_without_a_caller_is_only_for_the_doors_that_have_none()
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !Directory.Exists(Path.Combine(root.FullName, "src", "Files"))) root = root.Parent;
        var users = Directory.GetFiles(Path.Combine(root!.FullName, "src", "Files"), "*.cs", SearchOption.AllDirectories)
            .Where(f => File.ReadAllText(f).Contains("OpenOnBehalfAsync")).Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["PickRedeem.cs", "PickSave.cs", "PlaceAccess.cs", "ShareServices.cs"], users);
    }
}
