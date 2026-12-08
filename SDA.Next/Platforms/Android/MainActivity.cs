#if ANDROID
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.OS;
using Android.Views;
using Avalonia.Android;

namespace SdaNext;

[Activity(Label = "SDA.Next", MainLauncher = true, Exported = true,
    Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    WindowSoftInputMode = SoftInput.AdjustResize,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public class MainActivity : AvaloniaMainActivity
{
    private const int QrScanRequestCode = 4372;
    private TaskCompletionSource<string?>? qrScanCompletion;

    internal static MainActivity? Current { get; private set; }

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Current = this;
    }

    internal Task<string?> ScanQrAsync()
    {
        if (qrScanCompletion != null)
            throw new InvalidOperationException("二维码扫描已在进行中。");

        qrScanCompletion = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        StartActivityForResult(new Intent(this, typeof(QrScannerActivity)), QrScanRequestCode);
        return qrScanCompletion.Task;
    }

    protected override void OnActivityResult(int requestCode, Result resultCode, Intent? data)
    {
        base.OnActivityResult(requestCode, resultCode, data);
        if (requestCode != QrScanRequestCode) return;

        var completion = qrScanCompletion;
        qrScanCompletion = null;
        completion?.TrySetResult(resultCode == Result.Ok
            ? data?.GetStringExtra(QrScannerActivity.ResultTextExtra)
            : null);
    }

    protected override void OnDestroy()
    {
        if (ReferenceEquals(Current, this)) Current = null;
        qrScanCompletion?.TrySetResult(null);
        qrScanCompletion = null;
        base.OnDestroy();
    }
}
#endif
