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

    private static FuelFinderClient CreateClient(StubHttpMessageHandler stub) => new(
        new HttpClient(stub) { BaseAddress = new Uri("http://govuk.test/api/v1/") },
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["FuelFinderApi:ClientId"] = "test-client-id",
            ["FuelFinderApi:ClientSecret"] = "test-client-secret"
        }).Build(),
        NullLogger<FuelFinderClient>.Instance);
}
