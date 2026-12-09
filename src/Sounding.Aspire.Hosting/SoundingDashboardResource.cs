namespace Aspire.Hosting.ApplicationModel;

/// <summary>
/// The Sounding dashboard: receives what the agents send on its OTLP endpoint, keeps it in PostgreSQL, and serves
/// the web dashboard, the REST API (<c>/api/v1</c>) and the MCP server (<c>/mcp</c>) on its HTTP endpoint.
/// </summary>
/// <param name="name">The name of the resource.</param>
public sealed class SoundingDashboardResource(string name) : ContainerResource(name), IResourceWithConnectionString
{
    internal const string PrimaryEndpointName = "http";
    internal const string OtlpEndpointName = "otlp";

    private EndpointReference? _primaryEndpoint;
    private EndpointReference? _otlpEndpoint;

    /// <summary>
    /// Gets the dashboard's HTTP endpoint: its pages, REST API and MCP server.
    /// </summary>
    public EndpointReference PrimaryEndpoint => _primaryEndpoint ??= new(this, PrimaryEndpointName);

    /// <summary>
    /// Gets the endpoint agents and OpenTelemetry Collectors send to: OTLP/HTTP with protobuf, on port 4318.
    /// </summary>
    public EndpointReference OtlpEndpoint => _otlpEndpoint ??= new(this, OtlpEndpointName);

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
