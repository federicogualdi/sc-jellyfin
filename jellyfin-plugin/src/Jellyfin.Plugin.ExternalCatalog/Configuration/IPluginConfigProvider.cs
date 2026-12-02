namespace Jellyfin.Plugin.ExternalCatalog.Configuration;

/// <summary>Abstraction over the plugin configuration so services are testable.</summary>
public interface IPluginConfigProvider
{
    PluginConfiguration Current { get; }
}

/// <summary>Reads the live configuration from the <see cref="Plugin"/> singleton.</summary>
public sealed class PluginConfigProvider : IPluginConfigProvider
{
    public PluginConfiguration Current => Plugin.Instance?.Configuration ?? new PluginConfiguration();
}
