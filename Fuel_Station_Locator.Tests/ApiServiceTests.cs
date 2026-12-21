using System.Text.Json;
using Fuel_Station_Locator.ApiService.Controllers;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Fuel_Station_Locator.Tests;

[TestClass]
public class ApiServiceTests
{
    private const string Search = "/fuel-finder/near?latitude=51.5&longitude=-0.12";

    [TestMethod]
    public async Task GovUkErrorBodyIsNotReturnedToTheCaller()
    {
        const string marker = "UPSTREAM-SECRET-MARKER";
        var stub = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/pfs", StringComparison.Ordinal)
                // 401 is not retried, so the test does not wait for the backoff.
                ? StubHttpMessageHandler.Json($$"""{"error":"{{marker}}"}""", HttpStatusCode.Unauthorized)
                : StubHttpMessageHandler.GovUk(request));
        await using var factory = CreateFactory(stub);

        var response = await factory.CreateClient().GetAsync(Search);
        var body = await response.Content.ReadAsStringAsync();

        Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.DoesNotContain(marker, body);
    }

    [TestMethod]
    public async Task MalformedJsonFromGovUkReturns502()
    {
        var stub = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/pfs", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Json("[{")
                : StubHttpMessageHandler.GovUk(request));
        await using var factory = CreateFactory(stub);

        var response = await factory.CreateClient().GetAsync(Search);

        Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode);
    }

    [TestMethod]
    public async Task MaxDistanceOutside1To100Returns400()
    {
        await using var factory = CreateFactory(new StubHttpMessageHandler(StubHttpMessageHandler.GovUk));
        var client = factory.CreateClient();

        foreach (var distance in new[] { 0, 101, -5 })
        {
            var response = await client.GetAsync($"{Search}&maxDistanceMiles={distance}");

            Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode, $"maxDistanceMiles={distance}");
        }
    }

    [TestMethod]
    public async Task MaxDistanceAtTheLimitsOrOmittedReturns200()
    {
        await using var factory = CreateFactory(new StubHttpMessageHandler(StubHttpMessageHandler.GovUk));
        var client = factory.CreateClient();

        foreach (var query in new[] { "&maxDistanceMiles=1", "&maxDistanceMiles=100", "" })
        {
            var response = await client.GetAsync(Search + query);

            Assert.AreEqual(HttpStatusCode.OK, response.StatusCode, $"query '{query}'");
        }
    }

    [TestMethod]
    public async Task SearchFiltersByDistanceSortsNearestFirstAndReturnsTheE10Price()
    {
        // From the search point, "far" is about 3.5 miles north and "outside" about 69 miles north.
        var stub = new StubHttpMessageHandler(request =>
            request.RequestUri!.AbsolutePath.EndsWith("/pfs", StringComparison.Ordinal)
                ? StubHttpMessageHandler.Json("""
                    [{"node_id":"far","location":{"latitude":51.55,"longitude":-0.12}},
                     {"node_id":"outside","location":{"latitude":52.5,"longitude":-0.12}},
                     {"node_id":"a","location":{"latitude":51.501,"longitude":-0.12}}]
                    """)
                : StubHttpMessageHandler.GovUk(request));
        await using var factory = CreateFactory(stub);

        var response = await factory.CreateClient().GetAsync(Search + "&maxDistanceMiles=10");
        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var stations = json.RootElement.EnumerateArray().ToList();

        CollectionAssert.AreEqual(
            new[] { "a", "far" },
            stations.Select(s => s.GetProperty("nodeId").GetString()).ToArray());
        Assert.AreEqual(140.9m, stations[0].GetProperty("pricing").GetProperty("e10").GetProperty("valuePencePerUnit").GetDecimal());
    }

    // The controller is the entry-point type because both services have a global Program class.
    private static WebApplicationFactory<FuelFinderController> CreateFactory(StubHttpMessageHandler stub) =>
        new WebApplicationFactory<FuelFinderController>().WithWebHostBuilder(builder =>
        {
            builder.UseSetting("FuelFinderApi:BaseUrl", "http://govuk.test/api/v1");
            builder.UseSetting("FuelFinderApi:ClientId", "test-client-id");
            builder.UseSetting("FuelFinderApi:ClientSecret", "test-client-secret");
            builder.ConfigureServices(services => services
                .AddHttpClient("GovUkFuelFinder")
                .ConfigurePrimaryHttpMessageHandler(() => stub));
        });
}
