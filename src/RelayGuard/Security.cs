using System.Security.Cryptography;
using System.Text;

namespace RelayGuard;

public static class Security
{
    public static string Sign(string secret, string timestamp, Guid id, string eventType, string body) =>
        Convert.ToHexStringLower(HMACSHA256.HashData(Encoding.UTF8.GetBytes(secret),
            Encoding.UTF8.GetBytes($"{timestamp}.{id:D}.{eventType}.{body}")));

    public static bool Equal(string a, string b) => CryptographicOperations.FixedTimeEquals(
        SHA256.HashData(Encoding.UTF8.GetBytes(a)), SHA256.HashData(Encoding.UTF8.GetBytes(b)));

    public static bool Verify(string secret, string timestamp, Guid id, string eventType, string body, string signature, DateTimeOffset now)
    {
        if (!long.TryParse(timestamp, out var seconds)) return false;
        if (seconds < now.ToUnixTimeSeconds() - 300 || seconds > now.ToUnixTimeSeconds() + 300)
            return false;
        return Equal(Sign(secret, timestamp, id, eventType, body), signature);
    }
}

public static class RetryPolicy
{
    public static bool IsTransient(int status) => status is 408 or 429 || status is >= 500 and <= 599;
    public static TimeSpan Delay(int attempt, double baseSeconds) =>
        TimeSpan.FromSeconds(Math.Min(60, baseSeconds * Math.Pow(2, Math.Clamp(attempt - 1, 0, 10))));
}
