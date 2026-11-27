using System.Net;
using Xunit;

namespace Skod.Tests;

public class SessionAndTextTests
{
    [Fact]
    public void Session_roundtrips_cookies()
    {
        var session = new TrybeSession();
        var uri = new Uri(TrybeClient.BaseUrl);
        session.Cookies.SetCookies(uri, "production-shop-api_session=abc; expires=Fri, 27 Nov 2099 20:14:11 GMT; Max-Age=7200; path=/; secure; httponly; samesite=lax");
        session.Cookies.SetCookies(uri, "other=xyz; path=/");

        var restored = TrybeSession.Deserialize(session.Serialize());
        var header = restored.Cookies.GetCookieHeader(uri);
        Assert.Contains("production-shop-api_session=abc", header);
        Assert.Contains("other=xyz", header);
    }

    [Fact]
    public void Session_drops_expired_cookies_and_survives_garbage()
    {
        var session = new TrybeSession();
        session.Cookies.Add(new Cookie("old", "1", "/", "skodsborg.try.be") { Expires = DateTime.Now.AddMinutes(-5) });
        Assert.Equal("", TrybeSession.Deserialize(session.Serialize()).Cookies.GetCookieHeader(new Uri(TrybeClient.BaseUrl)));
        Assert.Equal(0, TrybeSession.Deserialize("not json").Cookies.Count);
    }

    [Fact]
    public void Clear_removes_all_cookies_from_requests()
    {
        var session = new TrybeSession();
        var uri = new Uri(TrybeClient.BaseUrl);
        session.Cookies.SetCookies(uri, "a=1; path=/");
        session.Clear();
        Assert.Equal("", session.Cookies.GetCookieHeader(uri));
    }

    [Theory]
    [InlineData("Skodsborg Cross (50 min.)", "cross", true)]
    [InlineData("Skodsborg Cross (50 min.)", "CROSS skodsborg", true)]
    [InlineData("Lone Hunæus", "hunæus", true)]
    [InlineData("Claudia Rønne", "rønne", true)]
    [InlineData("Skodsborg Cross (50 min.)", "yoga", false)]
    [InlineData("anything", "", true)]
    [InlineData("anything", null, true)]
    public void ContainsAll_matches_every_word(string text, string? filter, bool expected) =>
        Assert.Equal(expected, Text.ContainsAll(text, filter));
}
