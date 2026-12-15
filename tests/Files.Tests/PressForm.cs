using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;

namespace Files.Tests;

/// <summary>
/// The press of the button of a critical step (AUTH-15, decision 72) for a test that has no <c>ExplorerHost</c>: the page is read for the person's form token, then its form is posted as the browser does, with the purpose in <c>_confirms</c> when
/// <paramref name="purpose"/> is set and without it when not (then the answer is "Really?" and nothing changed). No <c>X-Base</c> header: the header of a script never presses.
/// </summary>
internal static class PressForm
{
    public static async Task<(HttpStatusCode Status, string Body, string? Location)> PostAsync(HttpClient client, string session, string url, string? purpose, params (string, string)[] fields)
    {
        var cookie = Cookies.SessionName(new AppId(FilesHost.AppIdValue), https: false) + "=" + session;
        using var get = new HttpRequestMessage(HttpMethod.Get, url);
        get.Headers.Add("Cookie", cookie);
        using var page = await client.SendAsync(get);
        var html = await page.Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"_token\"[^>]*value=\"([^\"]*)\"");
        Assert.True(token.Success, "the page holds no form token: " + html[..Math.Min(300, html.Length)]);
        var all = fields.Append(("_token", WebUtility.HtmlDecode(token.Groups[1].Value)));
        if (purpose is not null) all = all.Append(("_confirms", purpose));
        using var post = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(all.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        post.Headers.Add("Cookie", cookie);
        post.Headers.Add("Origin", "http://localhost");
        using var response = await client.SendAsync(post);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    /// <summary>Whether an answer is the "Really?" of a critical step: the same page with status 200 and the form of the question, no redirect.</summary>
    public static bool IsReally(HttpStatusCode status, string body) => status == HttpStatusCode.OK && body.Contains("id=\"really-form\"", StringComparison.Ordinal);
}
