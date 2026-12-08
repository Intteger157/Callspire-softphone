namespace Softphone
{
    /// <summary>The GitHub release available to install.</summary>
    public sealed class UpdateCheckResult
    {
        public UpdateInfo? GitHub { get; init; }

        public bool HasUpgrade(string currentVersion) => IsNewerThanCurrent(GitHub, currentVersion);

        public static bool IsNewerThanCurrent(UpdateInfo? info, string currentVersion) =>
            info != null && !string.IsNullOrWhiteSpace(info.Version) &&
            UpdateService.CompareVersions(currentVersion, info.Version) < 0;

        public UpdateInfo? NewestAvailable(string currentVersion) => HasUpgrade(currentVersion) ? GitHub : null;
    }
}
