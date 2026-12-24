using Android.Content;
using Android.Content.PM;
using Android.OS;

namespace SextaFeira.Android;

/// <summary>
/// Enquanto a pessoa entra numa conta pelo navegador, o Android congelaria o aplicativo, e a volta do login não teria quem a
/// recebesse. Dura no máximo três minutos e não faz mais nada.
/// </summary>
[Service(Exported = false, ForegroundServiceType = ForegroundService.TypeShortService)]
public sealed class LoginKeeper : Service
{
    private const string Channel = "login";

    public override IBinder? OnBind(Intent? intent) => null;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        ((NotificationManager)GetSystemService(NotificationService)!).CreateNotificationChannel(new NotificationChannel(Channel, "Entrar numa conta", NotificationImportance.Low));
        var back = PendingIntent.GetActivity(this, 0, PackageManager!.GetLaunchIntentForPackage(PackageName!), PendingIntentFlags.Immutable);
        var note = new Notification.Builder(this, Channel).SetContentTitle("Esperando você entrar na conta").SetContentText("Depois de autorizar, volte para a Sexta-feira.")
            .SetSmallIcon(global::Android.Resource.Drawable.IcDialogInfo).SetContentIntent(back).Build();
        if (OperatingSystem.IsAndroidVersionAtLeast(34)) StartForeground(1, note, ForegroundService.TypeShortService); else StartForeground(1, note);
        return StartCommandResult.NotSticky;
    }

    public override void OnTimeout(int startId) => StopSelf();
}
