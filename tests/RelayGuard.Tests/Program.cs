using System.Globalization;
using RelayGuard;
var cases = new List<(string Name, Action Test)>
{
    ("Signing accepts correct payload; rejects tampering and stale timestamps", () =>
    {
        var id = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var ts = now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var sig = Security.Sign("example-signing-key-for-test", ts, id, "order.created", "{\"x\":1}");
        Check(Security.Verify("example-signing-key-for-test", ts, id, "order.created", "{\"x\":1}", sig, now));
        Check(!Security.Verify("example-signing-key-for-test", ts, id, "order.created", "{\"x\":2}", sig, now));
        Check(!Security.Verify("example-signing-key-for-test", ts, id, "order.created", "{\"x\":1}", sig, now.AddMinutes(6)));
        Check(!Security.Verify("example-signing-key-for-test", ts, id, "order.updated", "{\"x\":1}", sig, now));
        Check(!Security.Verify("wrong-key", ts, id, "order.created", "{\"x\":1}", sig, now));
    }),
    ("Retry transient statuses and cap backoff", () =>
    {
        Check(RetryPolicy.IsTransient(429) && RetryPolicy.IsTransient(503));
        Check(!RetryPolicy.IsTransient(400) && !RetryPolicy.IsTransient(302));
        Check(RetryPolicy.Delay(1,2).TotalSeconds == 2);
        Check(RetryPolicy.Delay(4,2).TotalSeconds == 16);
        Check(RetryPolicy.Delay(99,2).TotalSeconds == 60);
    }),
    ("Same idempotency key returns existing event and rejects conflicting data", () => WithStore((s,p) =>
    {
        var first = s.Enqueue("key","order.created","{}",DateTimeOffset.UtcNow);
        var duplicate = s.Enqueue("key","order.created","{}",DateTimeOffset.UtcNow);
        Check(first.Created && !duplicate.Created && !duplicate.Conflict && duplicate.Delivery.Id == first.Delivery.Id);
        Check(s.Enqueue("key","order.created","{\"x\":1}",DateTimeOffset.UtcNow).Conflict);
    })),
    ("Queue survives restart and recovers interrupted deliveries", () => WithStore((s,p) =>
    {
        var eventId = s.Enqueue("key","order.created","{}",DateTimeOffset.UtcNow).Delivery.Id;
        var claimed = s.Claim(DateTimeOffset.UtcNow)!;
        Check(claimed.Attempts == 1 && claimed.Status == DeliveryStatus.Sending);
        var restarted = new QueueStore(p);
        Check(restarted.Get(eventId)?.Status == DeliveryStatus.Pending);
        var second = restarted.Claim(DateTimeOffset.UtcNow)!;
        Check(second.Id == eventId && second.Attempts == 2);
        restarted.Complete(eventId, DeliveryStatus.Delivered, DateTimeOffset.UtcNow, 200, null);
        Check(new QueueStore(p).Get(eventId)?.Status == DeliveryStatus.Delivered);
    })),
    ("Concurrent enqueue produces exactly one record", () => WithStore((s,p) =>
    {
        var ids = new System.Collections.Concurrent.ConcurrentBag<Guid>();
        Parallel.For(0,20,_ => ids.Add(s.Enqueue("shared","test","{}",DateTimeOffset.UtcNow).Delivery.Id));
        Check(ids.Distinct().Count() == 1 && s.List(100).Length == 1);
    })),
    ("Configured destination permits HTTPS and loopback HTTP, not remote HTTP", () =>
    {
        var o = new RelayOptions { ApiKey = new string('a',24),SigningKey = new string('b',24) };
        Check(o.Valid());
        o.Target = "http://example.com/webhook";
        Check(!o.Valid());
        o.Target = "https://example.com/webhook";
        Check(o.Valid());
        o.Target = "https://user:password@example.com/webhook";
        Check(!o.Valid());
    })
};
foreach (var (name, test) in cases) { test(); Console.WriteLine($"PASS: {name}"); }
Console.WriteLine($"{cases.Count} checks passed.");
static void Check(bool value) { if (!value) throw new Exception("Assertion failed"); }
static void WithStore(Action<QueueStore,string> test)
{
    var dir = Path.Combine(Path.GetTempPath(), "relayguard-test-" + Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(dir);
    try { var file = Path.Combine(dir,"queue.json"); test(new QueueStore(file),file); }
    finally { Directory.Delete(dir, true); }
}
