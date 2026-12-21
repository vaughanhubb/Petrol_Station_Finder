namespace Fuel_Station_Locator.ApiService.Services;

/// <summary>
/// Spaces the gov.uk calls to stay under the live limit of 100 requests per minute.
/// It sits inside the resilience handler so that retries are spaced too.
/// FuelFinderClient sends one request at a time, so this handler needs no lock.
/// </summary>
public class RequestSpacingHandler : DelegatingHandler
{
    private static readonly TimeSpan MinRequestInterval = TimeSpan.FromMilliseconds(650);
    private DateTimeOffset _lastRequest = DateTimeOffset.MinValue;

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var wait = _lastRequest + MinRequestInterval - DateTimeOffset.UtcNow;
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, cancellationToken);

        try
        {
            return await base.SendAsync(request, cancellationToken);
        }
        finally
        {
            _lastRequest = DateTimeOffset.UtcNow;
        }
    }
}
