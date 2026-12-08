using Bunit;

using Microsoft.Extensions.DependencyInjection;

using Novis.Dashboard.Components;

namespace Novis.Dashboard.Server.Tests;

public sealed class LiveStatusTests : DashboardTestContext
{
    [Fact]
    public void Pill_says_connecting_until_the_page_goes_live()
    {
        IRenderedComponent<DashboardHeader> layout = Render<DashboardHeader>();
        LiveStatus live = Services.GetRequiredService<LiveStatus>();

        Assert.Equal("Connecting", layout.Find(".nv-live").TextContent.Squash()); // prerendered, or the circuit never connected
        Assert.Contains("nv-offline", layout.Find(".nv-live").ClassName);

        live.State = LiveState.Live;
        layout.WaitForAssertion(() => Assert.Equal("Live", layout.Find(".nv-live").TextContent.Squash()));
        Assert.DoesNotContain("nv-offline", layout.Find(".nv-live").ClassName);

        live.State = LiveState.Reconnecting;
        layout.WaitForAssertion(() => Assert.Equal("Reconnecting", layout.Find(".nv-live").TextContent.Squash()));
    }
}
