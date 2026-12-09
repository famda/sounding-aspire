namespace Sounding.Aspire.Hosting;

internal static class SoundingDefaults
{
    public const string BundlePath = "/opt/sounding";
    public const string LauncherPath = BundlePath + "/run";
    public const string ConnectionStringVariable = "SOUNDING_CONNECTION_STRING";
    public const string DisplayNameVariable = "SOUNDING_DISPLAY_NAME";
    public const string OtlpEndpointVariable = "SOUNDING_OTLP_ENDPOINT";
    public const string DashboardUrlVariable = "SOUNDING_DASHBOARD_URL";
    public const int DashboardPort = 8080;
    public const int OtlpPort = 4318;
    public const string DashboardReadinessPath = "/readyz";
    public const string HostIdVariable = "SOUNDING_HOST_ID";
    public const string PodNamespaceVariable = "SOUNDING_POD_NAMESPACE";
    public const string PodNameVariable = "SOUNDING_POD_NAME";
    public const string PodUidVariable = "SOUNDING_POD_UID";
    public const string PodContainerVariable = "SOUNDING_POD_CONTAINER";
    public const string HostProcPath = "/host/proc";
    public const string HostProcVolumeName = "sounding-host-proc";
    public const string HostProcMount = "--mount=type=bind,source=/proc,target=" + HostProcPath + ",readonly";
    public const string ProcessDetailsCapabilityName = "SYS_PTRACE";
    public const string ProcessDetailsCapability = "--cap-add=" + ProcessDetailsCapabilityName;
}
