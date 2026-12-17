namespace NexoSferaApi.Models;

public enum SdkSyncStatus
{
    NotRun,
    AlreadyCurrent,
    Synchronized,
    PartialFailure,
    Failed,
    Skipped
}

public class SdkSyncResult
{
    public SdkSyncStatus Status { get; set; } = SdkSyncStatus.NotRun;
    public string? Message { get; set; }
    public string? LocalVersion { get; set; }
    public string? InstalledVersion { get; set; }

    /// <summary>The Nexo SDK release the bridge was built on (<c>BuildInfo.SdkVersion</c>), or "unknown".</summary>
    public string? BuiltSdkVersion { get; set; }

    /// <summary>
    /// True: the deployment (<see cref="InstalledVersion"/>) is another SDK release than <see cref="BuiltSdkVersion"/>;
    /// null when either is unknown.
    /// </summary>
    public bool? SdkVersionMismatch { get; set; }
    public string? DetectedInstallPath { get; set; }
    public int FilesCopied { get; set; }
    public int FilesSkipped { get; set; }
    public int FilesFailed { get; set; }
    public List<string> Errors { get; set; } = new();
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
