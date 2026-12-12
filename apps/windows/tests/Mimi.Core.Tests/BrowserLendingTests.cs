using Mimi.Core.Desktop;
using Xunit;

namespace Mimi.Core.Tests;

public class BrowserLendingTests
{
    [Fact]
    public void The_native_host_is_registered_once_from_the_pc_agent_folder()
    {
        Assert.Equal(
            Path.Combine(@"C:\Users\x", ".mimi", "browser-lending", "app.mimi.browser.cmd"),
            BrowserLending.WrapperPath(@"C:\Users\x"));
        Assert.Equal(
            Path.Combine(@"D:\app\pc-agent\src", "browser-lending", "install.ts"),
            BrowserLending.InstallScript(@"D:\app\pc-agent\src\main.ts"));
        Assert.Null(BrowserLending.InstallScript(null));
        Assert.Equal("app.mimi.browser", BrowserLending.HostName);
    }
}
