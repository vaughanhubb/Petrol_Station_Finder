using System.Text.Json;
using Fuel_Station_Locator.Web.Components;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Fuel_Station_Locator.Tests;

[TestClass]
public class WebProxyTests
{
    private const string Search = "/fuel-finder/near?latitude=51.5&longitude=-0.12";

    [TestMethod]
    public async Task A502FromTheApiServiceIsNotRetried()
    {
        var stub = new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("{}", HttpStatusCode.BadGateway));
        await using var factory = CreateFactory(stub);

        var response = await CreateClient(factory).GetAsync(Search);

        Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.AreEqual(1, stub.Count("/fuel-finder/near"));
    }

    [TestMethod]
    public async Task UnreachableApiServiceReturns502ProblemDetails()
    {
        var stub = new StubHttpMessageHandler(_ => throw new HttpRequestException("Connection refused"));
        await using var factory = CreateFactory(stub);

        var response = await CreateClient(factory).GetAsync(Search);

        Assert.AreEqual(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.AreEqual("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.AreEqual(502, json.RootElement.GetProperty("status").GetInt32());
    }

    [TestMethod]
    public async Task The31stSearchWithinOneMinuteReturns429()
    {
        await using var factory = CreateFactory(new StubHttpMessageHandler(_ => StubHttpMessageHandler.Json("[]")));
        var client = CreateClient(factory);

        for (var request = 1; request <= 30; request++)
        {
            var allowed = await client.GetAsync(Search);

            Assert.AreEqual(HttpStatusCode.OK, allowed.StatusCode, $"request {request}");
        }

        var rejected = await client.GetAsync(Search);

        Assert.AreEqual(HttpStatusCode.TooManyRequests, rejected.StatusCode);
    }

    private static WebApplicationFactory<App> CreateFactory(StubHttpMessageHandler stub) =>
        new WebApplicationFactory<App>().WithWebHostBuilder(builder => builder.ConfigureServices(services => services
            .AddHttpClient("apiservice")
            .ConfigurePrimaryHttpMessageHandler(() => stub)));

    // HTTPS so that the HTTPS redirection does not answer before the endpoint does.
    private static HttpClient CreateClient(WebApplicationFactory<App> factory) =>
        factory.CreateClient(new WebApplicationFactoryClientOptions { BaseAddress = new Uri("https://localhost") });
}
