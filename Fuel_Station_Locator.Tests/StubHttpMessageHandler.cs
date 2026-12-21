using System.Collections.Concurrent;
using System.Text;

namespace Fuel_Station_Locator.Tests;

/// <summary>
/// Replaces the network. Records each request path and answers with the response that the test supplies.
/// </summary>
internal sealed class StubHttpMessageHandler(
    Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
{
    private readonly ConcurrentQueue<string> _paths = new();

    public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> respond)
        : this((request, _) => Task.FromResult(respond(request)))
    {
    }

    public int Count(string pathSuffix) => _paths.Count(p => p.EndsWith(pathSuffix, StringComparison.Ordinal));

    public static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    /// <summary>The gov.uk answers for one forecourt with an E10 price.</summary>
    public static HttpResponseMessage GovUk(HttpRequestMessage request) => request.RequestUri!.AbsolutePath switch
    {
        var p when p.EndsWith("/oauth/generate_access_token", StringComparison.Ordinal) =>
            Json("""{"data":{"access_token":"t","expires_in":3600}}"""),
        var p when p.EndsWith("/pfs/fuel-prices", StringComparison.Ordinal) =>
            Json("""[{"node_id":"a","fuel_prices":[{"fuel_type":"E10","price":140.9}]}]"""),
        _ => Json("""[{"node_id":"a","trading_name":"A","location":{"latitude":51.5,"longitude":-0.12}}]""")
    };

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        _paths.Enqueue(request.RequestUri!.AbsolutePath);
        return respond(request, cancellationToken);
    }
}
