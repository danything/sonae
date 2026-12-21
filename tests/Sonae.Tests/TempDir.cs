namespace Sonae.Tests;

/// <summary>
/// 立てたアプリの一時のフォルダを消す。消している途中にファイルができて「Directory not empty」になったら、少し待って消し直す
/// (受信と通知は止めるときに終わりを待ち (Receiver.StopAsync)、閉じた DB は開き直さないが、念のため)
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
