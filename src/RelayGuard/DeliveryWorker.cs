using System.Globalization;
using System.Text;
using Microsoft.Extensions.Options;

namespace RelayGuard;

public sealed class DeliveryWorker(QueueStore store, IHttpClientFactory clients,
    IOptions<RelayOptions> options, ILogger<DeliveryWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var config = options.Value;
        while (!stoppingToken.IsCancellationRequested)
        {
            var delivery = store.Claim(DateTimeOffset.UtcNow);
            if (delivery is null)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(200), stoppingToken);
                continue;
            }

            int? status = null;
            bool retry;
            string? failure = null;
            try
            {
                using var client = clients.CreateClient("webhook");
                using var request = new HttpRequestMessage(HttpMethod.Post, config.Target);
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
                request.Content = new StringContent(delivery.Payload, Encoding.UTF8, "application/json");
                request.Headers.Add("X-Relay-Event-Id", delivery.Id.ToString("D"));
                request.Headers.Add("X-Relay-Event-Type", delivery.Type);
                request.Headers.Add("X-Relay-Timestamp", timestamp);
                request.Headers.Add("X-Relay-Attempt", delivery.Attempts.ToString(CultureInfo.InvariantCulture));
                request.Headers.Add("X-Relay-Signature", Security.Sign(config.SigningKey, timestamp, delivery.Id, delivery.Type, delivery.Payload));
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, stoppingToken);
                status = (int)response.StatusCode;
                if (response.IsSuccessStatusCode)
                {
                    store.Complete(delivery.Id, DeliveryStatus.Delivered, DateTimeOffset.UtcNow, status, null);
                    logger.LogInformation("Delivered event {EventId} on attempt {Attempt}", delivery.Id, delivery.Attempts);
                    continue;
                }
                retry = RetryPolicy.IsTransient(status.Value);
                failure = $"HTTP {status}";
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                // Snapshot remains Sending and is recovered on next startup.
                return;
            }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
            {
                retry = true;
                failure = ex is TaskCanceledException ? "Request timeout" : "Network failure";
            }
            var next = retry && delivery.Attempts < config.MaxAttempts
                ? DeliveryStatus.Pending : DeliveryStatus.DeadLetter;
            var due = DateTimeOffset.UtcNow.Add(RetryPolicy.Delay(delivery.Attempts, config.BaseDelaySeconds));
            store.Complete(delivery.Id, next, due, status, failure);
            logger.LogWarning("Event {EventId} attempt {Attempt} -> {Status}", delivery.Id, delivery.Attempts, next);
        }
    }
}
