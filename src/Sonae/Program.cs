using System.Globalization;
using Sonae;

// `sonae --vapid-key`: Web Push の鍵 (VAPID) を作って出し、終わる (docs/push.md)。Docker で入れる install.sh が使う
if (args.Contains("--vapid-key"))
{
    Console.WriteLine(Vapid.NewPrivateJwk());
    return;
}

// `sonae --speech <スレッドの数>`: 読み上げの合成だけの子プロセス (SpeechChild)。sonae が自分で起こす
if (args is ["--speech", var threads])
{
    SpeechChild.Run(int.Parse(threads, CultureInfo.InvariantCulture));
    return;
}

var app = App.Build(Settings.FromEnvironment(Environment.GetEnvironmentVariable));
AuthRoutes.Prefetch(app);
app.Run();
