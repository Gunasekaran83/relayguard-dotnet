using System.Text.Json;
using System.Text.Json.Serialization;

namespace RelayGuard;

/// <summary>Single-process durable queue; atomically replaces its snapshot on every transition.</summary>
public sealed class QueueStore
{
    private readonly object gate = new();
    private readonly string path;
    private List<Delivery> entries;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true, Converters = { new JsonStringEnumConverter() }
    };

    public QueueStore(string file)
    {
        path = Path.GetFullPath(file);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        entries = File.Exists(path)
            ? JsonSerializer.Deserialize<List<Delivery>>(File.ReadAllText(path), JsonOptions)
              ?? throw new InvalidDataException("Invalid queue snapshot.")
            : [];
        // Interrupted sends may have reached the receiver. Recover the same ID.
        if (entries.Any(e => e.Status == DeliveryStatus.Sending))
        {
            Commit(entries.Select(e => e.Status == DeliveryStatus.Sending
                ? e with { Status = DeliveryStatus.Pending, NextAttemptAt = DateTimeOffset.UtcNow }
                : e).ToList());
        }
    }

    public EnqueueResult Enqueue(string key, string type, string payload, DateTimeOffset now)
    {
        lock (gate)
        {
            var prior = entries.FirstOrDefault(e => e.Key == key);
            if (prior != null)
                return new(prior, false, prior.Type != type || prior.Payload != payload);
            var item = new Delivery(Guid.NewGuid(), key, type, payload,
                DeliveryStatus.Pending, 0, now, now);
            Commit([..entries, item]);
            return new(item, true, false);
        }
    }

    public Delivery? Claim(DateTimeOffset now)
    {
        lock (gate)
        {
            var item = entries.Where(e => e.Status == DeliveryStatus.Pending && e.NextAttemptAt <= now)
                .OrderBy(e => e.NextAttemptAt).ThenBy(e => e.CreatedAt).FirstOrDefault();
            if (item == null) return null;
            var claimed = item with { Status = DeliveryStatus.Sending, Attempts = item.Attempts + 1 };
            Replace(claimed);
            return claimed;
        }
    }

    public void Complete(Guid id, DeliveryStatus status, DateTimeOffset next, int? code, string? error)
    {
        lock (gate)
        {
            var item = entries.Single(e => e.Id == id);
            if (item.Status != DeliveryStatus.Sending)
                throw new InvalidOperationException("Only a claimed delivery may complete.");
            if (status == DeliveryStatus.Sending)
                throw new ArgumentException("Invalid completion state.");
            Replace(item with { Status = status, NextAttemptAt = next, LastStatus = code, LastError = error });
        }
    }

    public Delivery? Get(Guid id) { lock (gate) return entries.FirstOrDefault(e => e.Id == id); }
    public Delivery[] List(int limit) { lock (gate) return entries.OrderByDescending(e => e.CreatedAt).Take(limit).ToArray(); }

    private void Replace(Delivery item) => Commit(entries.Select(e => e.Id == item.Id ? item : e).ToList());

    private void Commit(List<Delivery> updated)
    {
        var temp = path + ".tmp";
        using (var stream = new FileStream(temp, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, updated, JsonOptions);
            stream.Flush(flushToDisk: true);
        }
        File.Move(temp, path, overwrite: true);
        entries = updated;
    }
}
