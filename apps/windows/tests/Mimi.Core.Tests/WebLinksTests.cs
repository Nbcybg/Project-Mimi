using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public class WebLinksTests
{
    [Theory]
    [InlineData("https://auth.example.com/oauth?state=a%20b&x=1")]
    [InlineData("http://127.0.0.1:1455/auth/callback")]
    public void A_web_address_opens(string link) => Assert.Equal(new Uri(link).AbsoluteUri, WebLinks.Safe(link));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("calc.exe")]
    [InlineData(@"C:\Windows\System32\calc.exe")]
    [InlineData(@"\\host\share\run.exe")]
    [InlineData("file:///C:/Windows/System32/calc.exe")]
    [InlineData("ms-settings:privacy")]
    [InlineData("javascript:alert(1)")]
    [InlineData("example.com/sign-in")]
    [InlineData("https://")]
    public void Anything_else_is_refused(string? link) => Assert.Null(WebLinks.Safe(link));
}
