using System.Net;
using Base.Ui;
using Files.Computers;

namespace Files.Tests.Computers;

/// <summary>The pure rules of connecting a computer with one tap. Every value is made up.</summary>
public sealed class ComputerRequestRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 29, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(ComputerRequestState.Waiting, 60, null, ComputerAnswer.Waiting)]
    [InlineData(ComputerRequestState.Waiting, 60, 3, ComputerAnswer.Waiting)]
    [InlineData(ComputerRequestState.Waiting, 60, 1, ComputerAnswer.Slower)]
    [InlineData(ComputerRequestState.Waiting, 0, null, ComputerAnswer.Expired)]
    [InlineData(ComputerRequestState.Allowed, 60, 3, ComputerAnswer.Key)]
    [InlineData(ComputerRequestState.Allowed, 60, 1, ComputerAnswer.Slower)]
    [InlineData(ComputerRequestState.Allowed, 0, 3, ComputerAnswer.Expired)]
    [InlineData(ComputerRequestState.Allowed, -60, null, ComputerAnswer.Expired)]
    [InlineData(ComputerRequestState.Denied, 60, 1, ComputerAnswer.Denied)]
    [InlineData(ComputerRequestState.Denied, -1, null, ComputerAnswer.Expired)]
    [InlineData(ComputerRequestState.Used, 60, 3, ComputerAnswer.Used)]
    [InlineData(ComputerRequestState.Used, -60, null, ComputerAnswer.Used)]
    public void What_the_computer_is_told(ComputerRequestState state, int endsIn, int? askedAgo, ComputerAnswer expected) =>
        Assert.Equal(expected, ComputerRequestRules.Answer(state, Now, Now.AddSeconds(endsIn), askedAgo is { } ago ? Now.AddSeconds(-ago) : null));

    [Theory]
    [InlineData("work-laptop", "work-laptop")]
    [InlineData("  Pia’s   Laptop_2.home ", "Pia’s Laptop_2.home")]
    [InlineData("Büro", "Büro")]
    [InlineData("Bu\u0308ro", "Bu\u0308ro")]                            // decomposed: the dots stay with their letter
    [InlineData("a\u0308\u0308\u0308\u0308", "a\u0308")]                 // but only one mark a letter
    [InlineData("<script>alert(1)</script>", "script alert 1 script")]
    [InlineData("x“ möchte. Drücke „Erlauben", "x möchte. Drücke Erlauben")]
    [InlineData("ab\u202Edc\u200B\r\n\tx", "ab dc x")]
    [InlineData("🖥️", "Computer")]
    [InlineData("", "Computer")]
    [InlineData(null, "Computer")]
    public void The_name_cannot_leave_its_quotes(string? raw, string expected) => Assert.Equal(expected, ComputerRequestRules.CleanName(raw));

    [Fact]
    public void A_long_name_is_cut_at_40()
    {
        Assert.Equal(new string('a', 40), ComputerRequestRules.CleanName(new string('a', 300)));
        Assert.Equal(new string('a', 39), ComputerRequestRules.CleanName(new string('a', 39) + " bcd"));          // no space at the end
        Assert.Equal(40, ComputerRequestRules.CleanName(string.Concat(Enumerable.Repeat("𝒳", 60))).EnumerateRunes().Count());
    }

    [Theory]
    [InlineData("192.168.1.20", "192.168.1.30", CameFrom.YourNetwork)]
    [InlineData("192.168.1.20", "192.168.2.30", CameFrom.PrivateNetwork)]
    [InlineData("10.8.0.2", "203.0.113.9", CameFrom.PrivateNetwork)]
    [InlineData("203.0.113.9", "203.0.113.9", CameFrom.YourNetwork)]
    [InlineData("203.0.113.9", "203.0.113.10", CameFrom.Elsewhere)]          // public neighbours are strangers
    [InlineData("2001:db8:1:2::5", "2001:db8:1:2:aaaa::9", CameFrom.YourNetwork)]
    [InlineData("2001:db8:1:3::5", "2001:db8:1:2::5", CameFrom.Elsewhere)]
    [InlineData("203.0.113.9", null, CameFrom.Elsewhere)]
    [InlineData(null, "203.0.113.9", CameFrom.Unknown)]
    [InlineData(null, null, CameFrom.Unknown)]
    public void Where_a_request_comes_from(string? theirs, string? yours, CameFrom expected) => Assert.Equal(expected, ComputerRequestRules.From(theirs, yours));

    [Theory]
    [InlineData("192.168.1.20", false, "192.168.1.20")]
    [InlineData("203.0.113.9", false, "203.0.113.9")]
    [InlineData("203.0.113.9", true, null)]          // a proxy nobody told the app about: the address is the proxy's
    [InlineData("192.168.16.1", false, null)]        // the gateway of this machine stands for everybody outside
    [InlineData("172.18.0.1", false, null)]          // Docker's range
    [InlineData("127.0.0.1", false, null)]
    [InlineData("::1", false, null)]
    [InlineData("fe80::1", false, null)]
    [InlineData("?", false, null)]
    [InlineData(null, false, null)]
    public void An_address_that_may_be_everybodys_is_unknown(string? ip, bool unread, string? expected) =>
        Assert.Equal(expected, ComputerRequestRules.OwnAddress(ip, unread, [IPAddress.Parse("192.168.16.1")]));

    [Fact]
    public void The_secrets_are_random_and_of_their_shape()
    {
        var codes = Enumerable.Range(0, 200).Select(_ => ComputerRequestRules.NewCode()).ToList();
        Assert.All(codes, c => Assert.True(ComputerRequestRules.IsCode(c)));
        Assert.Equal(200, codes.Distinct().Count());
        Assert.All(Enumerable.Range(0, 200), _ => Assert.Matches("^[0-9]{4}\\z", ComputerRequestRules.NewNumber()));
        Assert.Matches("^[A-Za-z0-9_-]{43}\\z", ComputerRequestRules.NewDevice());
        Assert.NotEqual(ComputerRequestRules.NewDevice(), ComputerRequestRules.NewDevice());
        foreach (var no in new[] { null, "", "abc", "0123456789ABCDEF", "0123456789abcdeg", "0123456789abcdef0" }) Assert.False(ComputerRequestRules.IsCode(no));
    }

    [Fact]
    public void The_code_for_the_terminal_is_the_code_of_the_link()
    {
        const string Link = "https://files.example.com/files/computers/allow?c=0123456789abcdef";
        var lines = ComputerRequestRules.QrLines(Link);
        var modules = Qr.Matrix(Link);
        Assert.All(lines, l => Assert.Equal(modules.Length + 4, l.Length));
        for (var y = 0; y < modules.Length; y++)
            for (var x = 0; x < modules.Length; x++)
                Assert.Equal(modules[y][x], ((lines[(y + 2) / 2][x + 2] - '0') & ((y + 2) % 2 == 0 ? 1 : 2)) != 0);
        Assert.Empty(ComputerRequestRules.QrLines("https://" + new string('a', 200) + ".example.com/"));
    }
}
