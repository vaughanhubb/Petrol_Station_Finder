using System.Collections.Concurrent;
using System.Net.Http.Headers;
using System.Text.Json;
using Fuel_Station_Locator.ApiService.Controllers;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging;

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

    [TestMethod]
    [DataRow("longitude=-0.12", DisplayName = "no latitude")]
    [DataRow("latitude=51.5", DisplayName = "no longitude")]
    [DataRow("latitude=NaN&longitude=-0.12", DisplayName = "NaN latitude")]
    [DataRow("latitude=51.5&longitude=NaN", DisplayName = "NaN longitude")]
    [DataRow("latitude=90.1&longitude=-0.12", DisplayName = "latitude above 90")]
    [DataRow("latitude=51.5&longitude=-180.1", DisplayName = "longitude below -180")]
    public async Task InvalidCoordinatesReturn400(string query)
    {
        await using var factory = CreateFactory(new StubHttpMessageHandler(StubHttpMessageHandler.GovUk));

        var response = await factory.CreateClient().GetAsync("/fuel-finder/near?" + query);

        Assert.AreEqual(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [TestMethod]
    public async Task SearchCoordinatesAreNotLogged()
    {
        var logs = new LogRecorder();
        await using var factory = CreateFactory(new StubHttpMessageHandler(StubHttpMessageHandler.GovUk))
            .WithWebHostBuilder(builder => builder.ConfigureLogging(logging => logging.AddProvider(logs)));

        await factory.CreateClient().GetAsync("/fuel-finder/near?latitude=51.4321&longitude=-0.8765");

        Assert.IsTrue(logs.Messages.Any(m => m.StartsWith("Found ", StringComparison.Ordinal)), "the search was logged");
        Assert.IsFalse(logs.Messages.Any(m => m.Contains("51.4321") || m.Contains("0.8765")));
    }

    [TestMethod]
    public async Task RetriesObeyTheRequestSpacing()
    {
        var times = new ConcurrentQueue<DateTimeOffset>();
        var stub = new StubHttpMessageHandler(request =>
        {
            if (!request.RequestUri!.AbsolutePath.EndsWith("/pfs", StringComparison.Ordinal))
                return StubHttpMessageHandler.GovUk(request);

            times.Enqueue(DateTimeOffset.UtcNow);
            if (times.Count > 1)
                return StubHttpMessageHandler.GovUk(request);

            // "Retry-After: 0" removes the backoff, so only the spacing can delay the retry.
            var busy = StubHttpMessageHandler.Json("{}", HttpStatusCode.TooManyRequests);
            busy.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.Zero);
            return busy;
        });
        await using var factory = CreateFactory(stub);

        var response = await factory.CreateClient().GetAsync(Search);

        Assert.AreEqual(HttpStatusCode.OK, response.StatusCode);
        var sent = times.ToArray();
        // 600 ms allows for the resolution of the system timer; 100 requests per minute is one each 600 ms.
        Assert.IsGreaterThanOrEqualTo(600, (sent[1] - sent[0]).TotalMilliseconds);
    }

    private sealed class LogRecorder : ILoggerProvider, ILogger
    {
        public ConcurrentQueue<string> Messages { get; } = new();

        public ILogger CreateLogger(string categoryName) => this;
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            Messages.Enqueue(formatter(state, exception));
        public void Dispose() { }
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
