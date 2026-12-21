namespace Sonae.Tests;

/// <summary>
/// 立てたアプリの一時のフォルダを消す。止めた後も、止める合図を待たない受信のループ (Receiver.Stop) が
/// 遅れて DB に書くと、消している途中にファイルができて「Directory not empty」になる。少し待って消し直す
/// </summary>
static class TempDir
{
    public static async Task DeleteAsync(string dir)
    {
        for (var i = 0; ; i++)
        {
            try
            {
                Directory.Delete(dir, recursive: true);
                return;
            }
            catch (IOException) when (i < 20)
            {
                await Task.Delay(100);
            }
        }
    }
}
