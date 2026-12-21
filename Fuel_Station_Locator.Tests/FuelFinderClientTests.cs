using Fuel_Station_Locator.ApiService.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;

namespace Fuel_Station_Locator.Tests;

[TestClass]
public class FuelFinderClientTests
{
    // Only stops a broken build from hanging the run; a passing test never waits this long.
    private static readonly TimeSpan HangGuard = TimeSpan.FromSeconds(10);

    [TestMethod]
    [DataRow(HttpStatusCode.OK, DisplayName = "empty array")]
    [DataRow(HttpStatusCode.NotFound, DisplayName = "404")]
    public async Task NoForecourtsOnFirstBatchIsAnErrorAndIsNotCached(HttpStatusCode status)
    {
        var recovered = false;
        var stub = new StubHttpMessageHandler(request =>
            !recovered && request.RequestUri!.AbsolutePath.EndsWith("/pfs", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Json("[]", status)
                : StubHttpMessageHandler.GovUk(request));
        var client = CreateClient(stub);

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetAllStationsAsync());
        recovered = true;
        var stations = await client.GetAllStationsAsync();

        Assert.AreEqual("a", stations.Single().NodeId);
    }

    [TestMethod]
    public async Task NoFuelPricesIsAnErrorAndIsNotCached()
    {
        var recovered = false;
        var stub = new StubHttpMessageHandler(request =>
            !recovered && request.RequestUri!.AbsolutePath.EndsWith("/pfs/fuel-prices", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Json("[]")
                : StubHttpMessageHandler.GovUk(request));
        var client = CreateClient(stub);

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetAllStationsAsync());
        recovered = true;
        var stations = await client.GetAllStationsAsync();

        Assert.AreEqual(140.9m, stations.Single().Pricing.E10?.ValuePencePerUnit);
    }

    [TestMethod]
    public async Task CancellingTheFirstCallerDoesNotCancelTheSharedLoad()
    {
        var pfsStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stub = new StubHttpMessageHandler(async (request, cancellationToken) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/pfs", StringComparison.Ordinal))
            {
                pfsStarted.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
            }

            return StubHttpMessageHandler.GovUk(request);
        });
        var client = CreateClient(stub);
        using var firstCaller = new CancellationTokenSource();

        var first = client.GetAllStationsAsync(firstCaller.Token);
        await pfsStarted.Task.WaitAsync(HangGuard);
        var second = client.GetAllStationsAsync();
        await firstCaller.CancelAsync();
        release.SetResult();
        var stations = await second.WaitAsync(HangGuard);

        Assert.AreEqual("a", stations.Single().NodeId);
        Assert.AreEqual(1, stub.Count("/pfs"));
    }

    [TestMethod]
    public async Task ARejectedTokenIsReplacedOnTheNextLoad()
    {
        var revoked = true;
        var stub = new StubHttpMessageHandler(request =>
            revoked && request.RequestUri!.AbsolutePath.EndsWith("/pfs", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Json("{}", HttpStatusCode.Unauthorized)
                : StubHttpMessageHandler.GovUk(request));
        var client = CreateClient(stub);

        await Assert.ThrowsExactlyAsync<HttpRequestException>(() => client.GetAllStationsAsync());
        revoked = false;
        await client.GetAllStationsAsync();

        Assert.AreEqual(2, stub.Count("/oauth/generate_access_token"));
    }

    [TestMethod]
    public async Task AStalledResponseBodyTimesOutAndDoesNotBlockTheNextLoad()
    {
        var stalled = true;
        var stub = new StubHttpMessageHandler(request =>
            stalled && request.RequestUri!.AbsolutePath.EndsWith("/pfs", StringComparison.Ordinal)
                ? new HttpResponseMessage { Content = new StalledContent() }
                : StubHttpMessageHandler.GovUk(request));
        var client = CreateClient(stub, requestTimeoutSeconds: "1");

        await Assert.ThrowsAsync<OperationCanceledException>(() => client.GetAllStationsAsync().WaitAsync(HangGuard));
        stalled = false;
        var stations = await client.GetAllStationsAsync().WaitAsync(HangGuard);

        Assert.AreEqual("a", stations.Single().NodeId);
    }

    /// <summary>A body that never arrives after the headers.</summary>
    private sealed class StalledContent : HttpContent
    {
        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            SerializeToStreamAsync(stream, context, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            Task.Delay(Timeout.Infinite, cancellationToken);

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }

    private static FuelFinderClient CreateClient(StubHttpMessageHandler stub, string? requestTimeoutSeconds = null) => new(
        new HttpClient(stub) { BaseAddress = new Uri("http://govuk.test/api/v1/") },
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FuelFinderApi:ClientId"] = "test-client-id",
            ["FuelFinderApi:ClientSecret"] = "test-client-secret",
            ["FuelFinderApi:RequestTimeoutSeconds"] = requestTimeoutSeconds
        }).Build(),
        NullLogger<FuelFinderClient>.Instance);
}
