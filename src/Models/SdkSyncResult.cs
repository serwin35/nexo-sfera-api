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

    /// <summary>
    /// The Nexo SDK release the bridge was built on (<c>BuildInfo.Values.SdkVersion</c>), or "unknown"; null when the
    /// check did not run.
    /// </summary>
    public string? BuiltSdkVersion { get; set; }

    /// <summary>
    /// True: the deployment (<see cref="InstalledVersion"/>: the one the sync picked, or the newest one the live check
    /// finds) is another SDK release than <see cref="BuiltSdkVersion"/>; null when either is unknown or there is none.
    /// </summary>
    public bool? SdkMismatch { get; set; }
    public string? DetectedInstallPath { get; set; }
    public int FilesCopied { get; set; }
    public int FilesSkipped { get; set; }
    public int FilesFailed { get; set; }
    public List<string> Errors { get; set; } = new();
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
}
