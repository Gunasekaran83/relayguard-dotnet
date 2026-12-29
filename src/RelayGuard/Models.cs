using System.Text.Json;

namespace RelayGuard;

public enum DeliveryStatus { Pending, Sending, Delivered, DeadLetter }
public record EventSubmission(string Type, JsonElement Payload);
public record Delivery(Guid Id, string Key, string Type, string Payload, DeliveryStatus Status,
    int Attempts, DateTimeOffset CreatedAt, DateTimeOffset NextAttemptAt,
    int? LastStatus = null, string? LastError = null);
public record DeliveryView(Guid Id, string Type, DeliveryStatus Status, int Attempts,
    DateTimeOffset CreatedAt, DateTimeOffset NextAttemptAt, int? LastStatus, string? LastError)
{
    public static DeliveryView From(Delivery d) => new(d.Id, d.Type, d.Status, d.Attempts,
        d.CreatedAt, d.NextAttemptAt, d.LastStatus, d.LastError);
}
public sealed record EnqueueResult(Delivery Delivery, bool Created, bool Conflict);

public sealed class RelayOptions
{
    public string ApiKey { get; set; } = "";
    public string SigningKey { get; set; } = "";
    public string Target { get; set; } = "http://127.0.0.1:5080/demo/receiver";
    public string StorePath { get; set; } = "data/deliveries.json";
    public int MaxAttempts { get; set; } = 5;
    public double BaseDelaySeconds { get; set; } = 2;
    public bool DemoReceiver { get; set; }

    public bool Valid() =>
        ApiKey.Length >= 24 && SigningKey.Length >= 24 &&
        !string.Equals(ApiKey, SigningKey, StringComparison.Ordinal) &&
        !string.IsNullOrWhiteSpace(StorePath) && MaxAttempts is >= 1 and <= 12 &&
        double.IsFinite(BaseDelaySeconds) && BaseDelaySeconds is >= 0.1 and <= 60 &&
        Uri.TryCreate(Target, UriKind.Absolute, out var uri) &&
        string.IsNullOrEmpty(uri.UserInfo) && string.IsNullOrEmpty(uri.Fragment) &&
        (uri.Scheme == Uri.UriSchemeHttps ||
         (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback));
}
