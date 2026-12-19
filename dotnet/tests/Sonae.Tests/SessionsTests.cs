namespace Sonae.Tests;

[TestClass]
public sealed class SessionsTests
{
    sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [TestMethod]
    public void 期限を過ぎた控えと消した控えは通さない()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"sonae-sessions-{Guid.NewGuid():N}");
        try
        {
            using var db = new Database(new Settings { DataDir = dir });
            var time = new FixedTime(DateTimeOffset.FromUnixTimeSeconds(1_800_000_000));
            var sessions = new Sessions(db, time);
            var a = sessions.Create("sub", "名前");
            var b = sessions.Create("sub", "名前");
            Assert.AreEqual("sub", sessions.Find(a.Id)!.Subject);
            sessions.Destroy(b.Id);
            Assert.IsNull(sessions.Find(b.Id));
            time.Now = time.Now.AddSeconds(Sessions.Ttl + 1);
            Assert.IsNull(sessions.Find(a.Id));
            Assert.IsNull(sessions.Find(null));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
