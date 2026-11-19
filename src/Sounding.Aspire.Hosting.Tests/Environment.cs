namespace Sounding.Aspire.Hosting.Tests;

internal static class Environment
{
    // The raw values the resource's callbacks set: references stay references, so tests can check what they point at.
    public static async Task<Dictionary<string, object>> RawAsync(IResource resource)
    {
        var variables = new Dictionary<string, object>();
        var context = new EnvironmentCallbackContext(
            new DistributedApplicationExecutionContext(DistributedApplicationOperation.Publish), resource, variables, CancellationToken.None);
        foreach (var annotation in resource.Annotations.OfType<EnvironmentCallbackAnnotation>())
        {
            await annotation.Callback(context);
        }

        return variables;
    }
}
