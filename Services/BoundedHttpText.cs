using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

namespace ZenithLauncher.Services;

internal static class BoundedHttpText
{
    internal const int AuthLimit = 256 * 1024;

    internal static CancellationTokenSource CreateDeadline(HttpClient client, CancellationToken ct)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(ct);
        source.CancelAfter(client.Timeout);
        return source;
    }

    internal static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url,
        HttpContent content, int limit, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = content };
        return await SendAsync(client, request, limit, ct).ConfigureAwait(false);
    }

    internal static async Task<HttpResponseMessage> SendAsync(HttpClient client,
        HttpRequestMessage request, int limit, CancellationToken ct)
    {
        using var deadline = CreateDeadline(client, ct);
        var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token).ConfigureAwait(false);
        try
        {
            await response.Content.LoadIntoBufferAsync(limit, deadline.Token).ConfigureAwait(false);
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }
}
