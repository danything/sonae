using Sonae;

// `sonae --vapid-key`: Web Push の鍵 (VAPID) を作って出し、終わる (docs/push.md)。Docker で入れる install.sh が使う
if (args.Contains("--vapid-key"))
{
    Console.WriteLine(Vapid.NewPrivateJwk());
    return;
}

var app = App.Build(Settings.FromEnvironment(Environment.GetEnvironmentVariable));
app.Run();
