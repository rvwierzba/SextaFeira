using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace SextaFeira.Android;

/// <summary>
/// Com a tela apagada ou outro aplicativo na frente, o Android calaria a música da janela dela. Este aviso a mantém tocando e traz
/// o botão de parar. Só existe enquanto há música e a pessoa está fora do aplicativo.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeMediaPlayback)]
public sealed class MusicKeeper : Service
{
    private const string Channel = "musica", StopIt = "parar";

    /// <summary>Quem para a música quando a pessoa toca em Parar.</summary>
    public static Action? Stopped { get; set; }

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        if (intent?.Action == StopIt) { Stopped?.Invoke(); StopSelf(); return StartCommandResult.NotSticky; }
        ((NotificationManager)GetSystemService(NotificationService)!).CreateNotificationChannel(new NotificationChannel(Channel, "Música", NotificationImportance.Low));
        var back = PendingIntent.GetActivity(this, 0, PackageManager!.GetLaunchIntentForPackage(PackageName!), PendingIntentFlags.Immutable);
        var stop = PendingIntent.GetService(this, 1, new Intent(this, typeof(MusicKeeper)).SetAction(StopIt), PendingIntentFlags.Immutable);
        var icon = global::Android.Graphics.Drawables.Icon.CreateWithResource(this, global::Android.Resource.Drawable.IcMediaPause);
        var note = new Notification.Builder(this, Channel).SetContentTitle("Spotify tocando na Sexta-feira").SetContentText("Toque para voltar.").SetOngoing(true)
            .SetSmallIcon(global::Android.Resource.Drawable.IcMediaPlay).SetContentIntent(back).AddAction(new Notification.Action.Builder(icon, "Parar", stop).Build()).Build();
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) StartForeground(2, note, ForegroundService.TypeMediaPlayback); else StartForeground(2, note);
        return StartCommandResult.NotSticky;
    }

    /// <summary>A pessoa tirou o aplicativo da lista: a janela acabou, e a música também.</summary>
    public override void OnTaskRemoved(Intent? rootIntent) => StopSelf();
}
