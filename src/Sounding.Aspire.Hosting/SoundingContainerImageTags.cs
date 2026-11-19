namespace Sounding.Aspire.Hosting;

internal static class SoundingContainerImageTags
{
    public const string Registry = "docker.io";
    public const string Image = "famda/sounding";
    public const string AgentTag = "agent-1.0.0";
    public const string DashboardTag = "dashboard-1.0.0";
    public const string AgentImage = Registry + "/" + Image + ":" + AgentTag;
}
