using BookingService.Application;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace BookingService.Infrastructure.Diagnostics.HealthChecks;

public class BookingServiceEventApiHealthCheck : IHealthCheck {
    readonly HttpClient _httpClient;

    public BookingServiceEventApiHealthCheck(IHttpClientFactory httpClientFactory) {
        _httpClient = httpClientFactory.CreateClient(nameof(IEventApiClient));
    }

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context,
            CancellationToken cancellationToken = new()) {
        try {
            using HttpResponseMessage response = await _httpClient.GetAsync("health/live", cancellationToken);

            return response.IsSuccessStatusCode
                    ? HealthCheckResult.Healthy("EventService is reachable")
                    : HealthCheckResult.Unhealthy($"EventService returned status code {(int)response.StatusCode}");
        } catch (Exception e) {
            return HealthCheckResult.Unhealthy("EventService health check failed", e);
        }
    }
}