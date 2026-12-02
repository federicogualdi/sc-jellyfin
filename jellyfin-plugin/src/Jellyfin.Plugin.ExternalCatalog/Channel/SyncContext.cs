namespace Jellyfin.Plugin.ExternalCatalog.Channel;

/// <summary>Per-call overrides applied while the catalog sync walks the channel (flows with the async call chain).</summary>
public sealed record SyncSettings(int MaxItems, int DelayMs);

public static class SyncContext
{
    private static readonly AsyncLocal<SyncSettings?> Value = new();

    public static SyncSettings? Current
    {
        get => Value.Value;
        set => Value.Value = value;
    }
}
