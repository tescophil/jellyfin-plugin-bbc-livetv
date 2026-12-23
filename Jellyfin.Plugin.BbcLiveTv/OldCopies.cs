using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ApplicationModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Jellyfin.Plugin.BbcLiveTv;

/// <summary>
/// Copes with an older copy of this plugin being loaded next to it.
/// </summary>
/// <remarks>
/// Jellyfin clears out old versions by folder name, so versions from before the plugin was renamed (1.38) stay in the
/// plugins folder. It marks them as superseded, but opening the plugin catalogue marks them as active again, and the
/// next start loads both. Jellyfin keeps one XML serializer per class name, so the second copy can't read the settings,
/// empties the settings file and stops Jellyfin from starting.
/// </remarks>
public static class OldCopies
{
    /// <summary>
    /// Takes out what an older copy has registered so far, so that it does nothing. Older copies load first, because
    /// Jellyfin loads plugins by name and the old names sort before "BBC TV".
    /// </summary>
    /// <param name="services">Jellyfin's services.</param>
    /// <returns>How many services were taken out.</returns>
    public static int RemoveServices(IServiceCollection services)
    {
        var old = services.Where(BelongsToOldCopy).ToList();
        foreach (var service in old)
        {
            services.Remove(service);
        }

        // Both copies have the same web addresses, which would make every request to them fail
        services.Configure<MvcOptions>(options => options.Conventions.Add(new RemoveControllers()));
        return old.Count;
    }

    /// <summary>
    /// Deletes the folders of older copies through Jellyfin, which marks them for deletion if they are in use.
    /// </summary>
    /// <param name="plugins">Jellyfin's plugin manager.</param>
    /// <param name="id">The plugin's id.</param>
    /// <param name="version">The running version.</param>
    /// <param name="logger">The logger.</param>
    /// <returns>The versions removed.</returns>
    public static IReadOnlyList<string> RemoveFolders(IPluginManager plugins, Guid id, Version version, ILogger logger)
    {
        var removed = new List<string>();
        foreach (var plugin in plugins.Plugins.Where(p => p.Id.Equals(id) && p.Version < version).ToList())
        {
            // Removing an active copy makes Jellyfin mark the other one (this one) as superseded, so turn it off first
            if (plugin.Manifest.Status == PluginStatus.Active)
            {
                plugins.DisablePlugin(plugin);
            }

            if (plugins.RemovePlugin(plugin))
            {
                logger.LogInformation("BBC TV: removed the old version {Version} in {Path}", plugin.Version, plugin.Path);
                removed.Add(plugin.Version.ToString());
            }
        }

        return removed;
    }

    /// <summary>
    /// Whether an assembly is another copy of this plugin.
    /// </summary>
    /// <param name="assembly">The assembly.</param>
    /// <returns>Whether it is.</returns>
    internal static bool IsOldCopy(Assembly? assembly)
    {
        var own = typeof(OldCopies).Assembly;
        return assembly is not null && assembly != own
            && string.Equals(assembly.GetName().Name, own.GetName().Name, StringComparison.Ordinal);
    }

    private static bool BelongsToOldCopy(ServiceDescriptor service)
        => !service.IsKeyedService
            && (IsOldCopy(service.ServiceType.Assembly)
                || IsOldCopy(service.ImplementationType?.Assembly)
                || IsOldCopy(service.ImplementationFactory?.Method.Module.Assembly)
                || (service.ImplementationInstance is ConfigureNamedOptions<MvcOptions> mvc && IsOldCopy(mvc.Action?.Method.Module.Assembly)));

    private sealed class RemoveControllers : IApplicationModelConvention
    {
        public void Apply(ApplicationModel application)
        {
            foreach (var controller in application.Controllers.Where(c => IsOldCopy(c.ControllerType.Assembly)).ToList())
            {
                application.Controllers.Remove(controller);
            }
        }
    }
}
