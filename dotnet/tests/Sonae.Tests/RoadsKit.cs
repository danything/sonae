using System.Net;

namespace Sonae.Tests;

/// <summary>通行止めと YouTube の試験の道具 (一時の DB・動かせる時計・偽の HTTP の応答)</summary>
static class RoadsKit
{
    /// <summary>試験ごとの DB (消すときに場所ごと消す)</summary>
    public sealed class TempDb : IDisposable
    {
        readonly string dir = Path.Combine(Path.GetTempPath(), $"sonae-roads-{Guid.NewGuid():N}");
        public readonly Database Db;

        public TempDb() => Db = new Database(new Settings { DataDir = dir });

        public void Dispose()
        {
            Db.Dispose();
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }

    public sealed class FakeTime(double ms) : TimeProvider
    {
        public double Ms { get; set; } = ms;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.FromUnixTimeMilliseconds((long)Ms);
    }

    public static HttpResponseMessage Redirect(int status, string location)
    {
        var res = new HttpResponseMessage((HttpStatusCode)status) { Content = new ByteArrayContent([]) };
        res.Headers.TryAddWithoutValidation("location", location);
        return res;
    }

    public static HttpResponseMessage Json(string body) => ForeignKit.Ok(body, ("content-type", "application/json"));
}
