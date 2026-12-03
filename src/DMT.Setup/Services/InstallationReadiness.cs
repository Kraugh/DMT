using System.IO;
using System.Net.Http;
using System.Text.Json;

namespace DMT.Setup.Services;

public static partial class LocalServiceDeployment
{
    // SCM Running can precede both Kestrel listening and the Caddy child becoming ready.
    public static async Task WaitForReadyAsync(HttpClient client, Uri address, string instance, string version,
        CancellationToken cancellationToken, TimeSpan? timeout = null)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        deadline.CancelAfter(timeout ?? TimeSpan.FromSeconds(60));
        Exception? last = null;
        try
        {
            while (true)
            {
                try
                {
                    foreach (var path in new[] { "/login", "/health/inventory" })
                    {
                        using var response = await client.GetAsync(new Uri(address, path), deadline.Token);
                        response.EnsureSuccessStatusCode();
                        if (!response.Headers.TryGetValues("X-DMT-Instance", out var values) || !values.Contains(instance))
                            throw new IOException("installed_health_instance_mismatch");
                        if (path == "/health/inventory")
                        {
                            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync(deadline.Token));
                            if (!body.RootElement.TryGetProperty("version", out var actual) || actual.GetString() != version)
                                throw new IOException("installed_health_version_mismatch");
                        }
                    }
                    return;
                }
                catch (HttpRequestException error) { last = error; }
                catch (TaskCanceledException error) when (!deadline.IsCancellationRequested) { last = error; }
                await Task.Delay(250, deadline.Token);
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        { throw new IOException("installed_https_readiness_timeout", last); }
    }
}
