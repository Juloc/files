using System.Net;
using Files.Explorer;
using Files.Julos;
using Files.Tests.Explorer;
using Microsoft.Extensions.DependencyInjection;

namespace Files.Tests.Connections;

/// <summary>The screens of decisions 69 and 70 that carry a rule: the add page exists only without JulOS, a typed password never comes back in a page, and the script's words are all written by the explorer's page. Everything is made up (SEC-06).</summary>
public sealed class MachinePageTests
{
    [Fact]
    public async Task The_add_page_asks_for_an_address_and_a_name_without_JulOS_and_is_refused_with_JulOS()
    {
        await using (var alone = await ExplorerHost.StartAsync())
        {
            var page = await alone.GetAsync("/files/machines/add", alone.Admin);
            Assert.Equal(HttpStatusCode.OK, page.Status);
            Assert.Contains("name=\"address\"", page.Body);
            Assert.Contains("name=\"name\"", page.Body);
        }
        var fake = new FakeJulos();
        await using var with = await ExplorerHost.StartAsync(s => { s.AddSingleton<IJulosDoors>(fake); s.AddSingleton<IJulosLink>(fake); });
        var refused = await with.GetAsync("/files/machines/add", with.Admin);
        Assert.NotEqual(HttpStatusCode.OK, refused.Status);
        Assert.DoesNotContain("name=\"address\"", refused.Body);
        await with.ProofAsync(with.AdminId);   // a fresh proof first (AUTH-15), so the refusal comes from the JulOS mode and not from the step-up question
        var post = await with.PostAsync("/files/machines/add", with.Admin, ("address", "nas.example.com"), ("name", "NAS"));
        Assert.NotEqual(HttpStatusCode.SeeOther, post.Status);
        Assert.Equal(0, await with.CountAsync("select count(*) from files_connections"));
    }

    [Fact]
    public async Task A_typed_password_and_a_wrong_logon_never_come_back_in_the_logon_card()
    {
        await using var h = await ExplorerHost.StartAsync();
        var card = await h.GetAsync("/files?place=locked", h.Admin);
        Assert.Contains("name=\"remember\"", card.Body);
        Assert.Contains("checked", card.Body);
        Assert.Contains("type=\"password\"", card.Body);
        const string typed = "typed-made-up-7731";
        var wrong = await h.PostAsync("/files?place=locked", h.Admin, ("login", "pia"), ("password", typed), ("remember", "1"));
        Assert.DoesNotContain(typed, wrong.Body);
        Assert.Contains("type=\"password\"", wrong.Body);
    }

    [Fact]
    public async Task The_explorer_writes_every_new_word_of_the_script_in_both_languages()
    {
        await using var h = await ExplorerHost.StartAsync();
        string[] keys = ["files.sub_julos", "files.sub_julos_plain", "files.sub_own", "files.fx.usage_used", "files.fx.usage_login", "files.fx.machine_add", "files.fx.machine_add_sub", "files.fx.machine_remove", "files.fx.machine_remove_text", "files.fx.machine_forget",
            "files.fx.machine_forget_text", "files.fx.machine_removed", "files.fx.login_title", "files.fx.login_text", "files.fx.password_text", "files.fx.login", "files.fx.password", "files.fx.remember", "files.fx.login_go", "files.fx.changed_title", "files.fx.changed_text",
            "files.fx.changed_no", "files.fx.changed_go", "err.files.login_required", "err.files.password_required", "err.files.logon_failed", "err.files.host_key_changed", "err.files.unreachable"];
        foreach (var lang in new[] { "en", "de" })
        {
            var html = (await h.GetAsync("/files?place=mine", h.Admin, ("Accept-Language", lang))).Body;
            foreach (var key in keys) Assert.True(html.Contains("data-t-" + key.Replace('.', '-').Replace('_', '-') + "=", StringComparison.Ordinal), $"{key} is not written ({lang}).");
        }
    }
}
