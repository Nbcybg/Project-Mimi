using Mimi.Core.Desktop;

namespace Mimi.Core.Tests;

public class GreetingTests
{
    [Theory]
    [InlineData(0, "chatlist.hello_at_night")]
    [InlineData(4, "chatlist.hello_at_night")]
    [InlineData(5, "chatlist.good_morning")]
    [InlineData(11, "chatlist.good_morning")]
    [InlineData(12, "chatlist.good_afternoon")]
    [InlineData(16, "chatlist.good_afternoon")]
    [InlineData(17, "chatlist.good_evening")]
    [InlineData(21, "chatlist.good_evening")]
    [InlineData(22, "chatlist.hello_at_night")]
    [InlineData(23, "chatlist.hello_at_night")]
    public void Each_hour_has_its_hello(int hour, string key) => Assert.Equal(key, Greeting.For(hour).Name);
}
