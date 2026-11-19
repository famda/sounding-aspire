namespace Aspire.Hosting.ApplicationModel;

/// <summary>
/// The Sounding dashboard: reads what the agents write to the shared PostgreSQL database and serves the web
/// dashboard, the REST API (<c>/api/v1</c>) and the MCP server (<c>/mcp</c>).
/// </summary>
/// <param name="name">The name of the resource.</param>
public sealed class SoundingDashboardResource(string name) : ContainerResource(name), IResourceWithConnectionString
{
    internal const string PrimaryEndpointName = "http";

    private EndpointReference? _primaryEndpoint;

    /// <summary>
    /// Gets the dashboard's HTTP endpoint.
    /// </summary>
    public EndpointReference PrimaryEndpoint => _primaryEndpoint ??= new(this, PrimaryEndpointName);

    /// <summary>
    /// Gets the URL of the dashboard's MCP server, for AI assistants and MCP clients.
    /// </summary>
    public ReferenceExpression McpUrlExpression =>
        ReferenceExpression.Create($"{PrimaryEndpoint.Property(EndpointProperty.Url)}/mcp");

    /// <summary>
    /// Gets the connection string expression for the dashboard, in the form <c>Endpoint=http://host:port</c>.
    /// </summary>
    public ReferenceExpression ConnectionStringExpression =>
        ReferenceExpression.Create($"Endpoint={PrimaryEndpoint.Property(EndpointProperty.Url)}");
}
