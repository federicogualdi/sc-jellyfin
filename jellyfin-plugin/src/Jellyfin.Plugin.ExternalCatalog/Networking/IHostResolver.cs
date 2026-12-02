namespace Jellyfin.Plugin.ExternalCatalog.Networking;

/// <summary>Resolves, validates and rotates the active base URL.</summary>
public interface IHostResolver
{
    /// <summary>Returns a healthy base URL not in <paramref name="exclude"/>, or null if none is reachable.</summary>
    Task<string?> GetActiveHostAsync(IReadOnlyCollection<string>? exclude, CancellationToken cancellationToken);

    /// <summary>
    /// Reports a failure on <paramref name="host"/>: drops it from the cache and re-probes it.
    /// Returns true if the host is still alive (so the error was resource-specific), false if it was quarantined.
    /// </summary>
    Task<bool> ReportFailureAsync(string host, CancellationToken cancellationToken);

    /// <summary>Hard invalidation (DNS error, timeout): quarantine without re-probing.</summary>
    void Invalidate(string host);
}
