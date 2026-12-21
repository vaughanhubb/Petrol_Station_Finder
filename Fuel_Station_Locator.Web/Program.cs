using System.Threading.RateLimiting;
using Fuel_Station_Locator.Web.Components;
using Polly;

var builder = WebApplication.CreateBuilder(args);

// Add service defaults & Aspire client integrations.
builder.AddServiceDefaults();

// Statically rendered page; all interactivity is in wwwroot/app.js
builder.Services.AddRazorComponents();

// HttpClient for the ApiService, resolved via Aspire service discovery
// (falls back to "services:apiservice" in appsettings.Development.json when run without the AppHost).
// The first search after startup can wait for every forecourt to download in 500-record batches, so allow extra time.
#pragma warning disable EXTEXP0001 // RemoveAllResilienceHandlers: replace the 10s default from ServiceDefaults
builder.Services.AddHttpClient("apiservice", client => client.BaseAddress = new Uri("https+http://apiservice"))
    .RemoveAllResilienceHandlers()
#pragma warning restore EXTEXP0001
    .AddStandardResilienceHandler(options =>
    {
        options.AttemptTimeout.Timeout = TimeSpan.FromMinutes(2);
        options.TotalRequestTimeout.Timeout = TimeSpan.FromMinutes(3);
        options.CircuitBreaker.SamplingDuration = TimeSpan.FromMinutes(5);
        // The ApiService already retries gov.uk; a second layer here would multiply the attempts.
        options.Retry.ShouldHandle = _ => ValueTask.FromResult(false);
    });

// Searches return large responses to anonymous callers, so limit each client address
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.AddPolicy("search", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress,
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 30, Window = TimeSpan.FromMinutes(1) }));
});

var app = builder.Build();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
    app.UseHsts();

    // Not in Development, where the policy would block the scripts that the .NET tools add to the page
    app.Use((context, next) =>
    {
        var headers = context.Response.Headers;
        headers.ContentSecurityPolicy = "default-src 'self'; img-src 'self' data:; " +
            "connect-src 'self' https://nominatim.openstreetmap.org; " +
            "object-src 'none'; base-uri 'self'; form-action 'self'; frame-ancestors 'none'";
        headers.XContentTypeOptions = "nosniff";
        // Nominatim's usage policy needs the site's origin in the Referer header, so do not use no-referrer
        headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
        return next(context);
    });
}

app.UseHttpsRedirection();
app.UseAntiforgery();
app.UseRateLimiter();

app.MapStaticAssets();
app.MapRazorComponents<App>();

// Proxy browser searches (app.js) to the ApiService, which holds the gov.uk Fuel Finder credentials
app.MapGet("/fuel-finder/near", async (HttpContext context, IHttpClientFactory httpClientFactory, ILogger<Program> logger, CancellationToken cancellationToken) =>
{
    var client = httpClientFactory.CreateClient("apiservice");
    HttpResponseMessage response;
    try
    {
        response = await client.GetAsync("/fuel-finder/near" + context.Request.QueryString, cancellationToken);
    }
    catch (Exception ex) when (ex is HttpRequestException or ExecutionRejectedException)
    {
        logger.LogError(ex, "Error calling the ApiService");
        await Results.Problem(title: "Fuel search unavailable", detail: "Try again in a few minutes.",
            statusCode: StatusCodes.Status502BadGateway).ExecuteAsync(context);
        return;
    }

    using (response)
    {
        context.Response.StatusCode = (int)response.StatusCode;
        context.Response.ContentType = response.Content.Headers.ContentType?.ToString() ?? "application/json";
        await response.Content.CopyToAsync(context.Response.Body, cancellationToken);
    }
}).RequireRateLimiting("search");

app.MapDefaultEndpoints();

app.Run();
