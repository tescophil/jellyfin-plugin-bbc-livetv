using System;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Jellyfin.Plugin.BbcLiveTv;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Jellyfin.Plugin.BbcLiveTv.Tests;

public class OldCopiesTests
{
    [Fact]
    public void TakesOutEverythingAnotherCopyRegistered()
    {
        var own = typeof(OldCopies).Assembly;
        var context = new CopyContext();
        var copy = context.LoadFromAssemblyPath(own.Location);
        Assert.NotSame(own, copy);

        var services = new ServiceCollection();
        services.AddSingleton("keep me");
        var registrator = (IPluginServiceRegistrator)Activator.CreateInstance(copy.GetType(typeof(PluginServiceRegistrator).FullName!)!)!;
        registrator.RegisterServices(services, null!);
        Assert.True(services.Count > 5);

        // The hosted service, the plugin's own services and the MVC options (the copy's filter and convention) all go
        Assert.True(OldCopies.RemoveServices(services) >= 9);
        Assert.Contains(services, s => "keep me".Equals(s.ImplementationInstance));
        Assert.DoesNotContain(services, s => s.ServiceType.Name == "IHostedService" || s.ServiceType.Assembly == copy);
    }

    [Theory]
    [InlineData("http://192.168.1.2:8096/BbcLiveTv/playlist.m3u?key=d21cc9a37de74eda875fcf7ee5a118c3", "d21cc9a37de74eda875fcf7ee5a118c3")]
    [InlineData("http://192.168.1.2:8096/BbcLiveTv/playlist.m3u?key=", null)]
    [InlineData("http://192.168.1.2:8096/PlutoTv/playlist.m3u?key=d21cc9a37de74eda875fcf7ee5a118c3", null)]
    [InlineData(null, null)]
    public void FindsTheKeyInTheTunersAddress(string? url, string? key) => Assert.Equal(key, LiveTvRegistration.KeyFromUrl(url));

    private sealed class CopyContext : AssemblyLoadContext
    {
        protected override Assembly? Load(AssemblyName assemblyName) => null;
    }
}
