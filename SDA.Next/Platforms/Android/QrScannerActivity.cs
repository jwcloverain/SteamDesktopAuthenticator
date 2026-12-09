#if ANDROID
using Android;
using Android.App;
using Android.Content.PM;
using Android.Graphics;
using Android.Hardware.Camera2;
using Android.Hardware.Camera2.Params;
using Android.OS;
using Android.Views;
using Android.Widget;
using Java.Interop;
using Xamarin.Google.MLKit.Vision.BarCode;
using Xamarin.Google.MLKit.Vision.Barcode.Common;
using Xamarin.Google.MLKit.Vision.Common;

namespace SdaNext;

[Activity(Label = "扫描二维码", Exported = false,
    Theme = "@style/Theme.AppCompat.DayNight.NoActionBar",
    ScreenOrientation = ScreenOrientation.Portrait)]
internal sealed class QrScannerActivity : Activity, TextureView.ISurfaceTextureListener
{
    internal const string ResultTextExtra = "sdanext.qr.text";
    private const int CameraPermissionRequest = 1;
    private const int PreviewWidth = 1280;
    private const int PreviewHeight = 720;

    private readonly Handler mainHandler = new(Looper.MainLooper!);
    private TextureView preview = null!;
    private TextView status = null!;
    private CameraDevice? camera;
    private CameraCaptureSession? captureSession;
    private Surface? cameraSurface;
    private IBarcodeScanner? barcodeScanner;
    private bool resumed;
    private bool openingCamera;
    private int cameraGeneration;
    private bool processingFrame;
    private bool completed;
    private long lastFrameTime;
    private int imageRotation;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
        barcodeScanner = BarcodeScanning.GetClient(new BarcodeScannerOptions.Builder()
            .SetBarcodeFormats(Barcode.FormatQrCode)
            .Build());

        preview = new TextureView(this);
        preview.SurfaceTextureListener = this;
        status = new TextView(this)
        {
            Text = "将 Steam 登录二维码放入取景框中",
            Gravity = GravityFlags.Center,
            TextSize = 16
        };
        status.SetTextColor(Color.White);

        var root = new LinearLayout(this) { Orientation = Orientation.Vertical };
        root.SetBackgroundColor(Color.Black);
        root.AddView(preview, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, 0, 1));
        root.AddView(status, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent) { BottomMargin = 16 });
        var cancel = new Button(this) { Text = "取消" };
        cancel.Click += (_, _) => Finish();
        root.AddView(cancel, new LinearLayout.LayoutParams(
            ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.WrapContent)
        {
            LeftMargin = 24,
            RightMargin = 24,
            BottomMargin = 20
        });
        SetContentView(root);

        if (CheckSelfPermission(Manifest.Permission.Camera) == Permission.Granted)
            OpenCameraWhenReady();
        else
            RequestPermissions([Manifest.Permission.Camera], CameraPermissionRequest);
    }

    public override void OnRequestPermissionsResult(int requestCode, string[] permissions, Permission[] grantResults)
    {
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
        if (requestCode != CameraPermissionRequest) return;
        if (grantResults.Length > 0 && grantResults[0] == Permission.Granted)
            OpenCameraWhenReady();
        else
            Finish();
    }

    protected override void OnResume()
    {
        base.OnResume();
        resumed = true;
        OpenCameraWhenReady();
    }

    protected override void OnPause()
    {
        resumed = false;
        CloseCamera();
        base.OnPause();
    }

    protected override void OnDestroy()
    {
        resumed = false;
        CloseCamera();
        barcodeScanner?.Close();
        barcodeScanner = null;
        mainHandler.Dispose();
        base.OnDestroy();
    }

    public void OnSurfaceTextureAvailable(SurfaceTexture surface, int width, int height) => OpenCameraWhenReady();
    public void OnSurfaceTextureSizeChanged(SurfaceTexture surface, int width, int height) { }
    public bool OnSurfaceTextureDestroyed(SurfaceTexture surface) => true;
    public void OnSurfaceTextureUpdated(SurfaceTexture surface) => ScanFrameIfReady();

    private void OpenCameraWhenReady()
    {
        if (IsFinishing || !resumed || openingCamera || camera != null || !preview.IsAvailable ||
            CheckSelfPermission(Manifest.Permission.Camera) != Permission.Granted) return;

        openingCamera = true;
        var generation = ++cameraGeneration;
        try
        {
            var cameraManager = (CameraManager)GetSystemService(CameraService)!;
            var cameraId = cameraManager.GetCameraIdList().FirstOrDefault(id =>
            {
                var characteristics = cameraManager.GetCameraCharacteristics(id);
                return characteristics.Get(CameraCharacteristics.LensFacing) is Java.Lang.Integer facing &&
                    facing.IntValue() == (int)LensFacing.Back;
            }) ?? cameraManager.GetCameraIdList().First();
            var cameraCharacteristics = cameraManager.GetCameraCharacteristics(cameraId);
            var sensorOrientation = ((Java.Lang.Integer)cameraCharacteristics.Get(CameraCharacteristics.SensorOrientation)!).IntValue();
            var displayRotation = WindowManager!.DefaultDisplay!.Rotation switch
            {
                SurfaceOrientation.Rotation90 => 90,
                SurfaceOrientation.Rotation180 => 180,
                SurfaceOrientation.Rotation270 => 270,
                _ => 0
            };
            imageRotation = (sensorOrientation - displayRotation + 360) % 360;
            preview.SurfaceTexture!.SetDefaultBufferSize(PreviewWidth, PreviewHeight);
            cameraManager.OpenCamera(cameraId, new CameraStateCallback(this, generation), mainHandler);
        }
        catch (Exception)
        {
            openingCamera = false;
            status.Text = "无法打开摄像头。请检查相机权限后重试。";
        }
    }

    private void OnCameraOpened(CameraDevice device, int generation)
    {
        if (generation != cameraGeneration)
        {
            device.Close();
            return;
        }
        openingCamera = false;
        if (IsFinishing || !resumed)
        {
            device.Close();
            return;
        }
        camera = device;
        try
        {
            var surface = cameraSurface = new Surface(preview.SurfaceTexture);
            var request = device.CreateCaptureRequest(CameraTemplate.Preview);
            request.AddTarget(surface);
            var callback = new CaptureSessionCallback(this, request, generation);
            if (OperatingSystem.IsAndroidVersionAtLeast(28))
            {
                var configuration = new SessionConfiguration(
                    (int)SessionType.Regular,
                    [new OutputConfiguration(surface)],
                    MainExecutor!,
                    callback);
                device.CreateCaptureSession(configuration);
            }
            else
                device.CreateCaptureSession([surface], callback, mainHandler);
        }
        catch (Exception)
        {
            CloseCamera();
            status.Text = "无法初始化摄像头预览。";
        }
    }

    private void OnSessionConfigured(CameraCaptureSession session, CaptureRequest.Builder request, int generation)
    {
        if (generation != cameraGeneration || IsFinishing || !resumed || camera == null)
        {
            session.Close();
            return;
        }
        captureSession = session;
        try
        {
            session.SetRepeatingRequest(request.Build(), null, mainHandler);
        }
        catch (Exception)
        {
            CloseCamera();
            status.Text = "无法启动摄像头预览。";
        }
    }

    private void ScanFrameIfReady()
    {
        if (completed || processingFrame || barcodeScanner == null || !preview.IsAvailable) return;
        var now = SystemClock.ElapsedRealtime();
        if (now - lastFrameTime < 450) return;
        lastFrameTime = now;
        var bitmap = preview.GetBitmap(800, 1000);
        if (bitmap == null) return;

        processingFrame = true;
        try
        {
            barcodeScanner.Process(InputImage.FromBitmap(bitmap, imageRotation))
                .AddOnCompleteListener(new ScanCompleteListener(this, bitmap));
        }
        catch
        {
            bitmap.Dispose();
            processingFrame = false;
        }
    }

    private void OnFrameProcessed(Bitmap bitmap, Android.Gms.Tasks.Task task)
    {
        bitmap.Dispose();
        processingFrame = false;
        if (completed || !task.IsSuccessful || task.Result is not { } result) return;

        var barcodes = result.JavaCast<Java.Util.IList>();
        for (var index = 0; index < barcodes.Size(); index++)
        {
            var barcode = barcodes.Get(index)?.JavaCast<Barcode>();
            if (string.IsNullOrWhiteSpace(barcode?.RawValue)) continue;
            completed = true;
            SetResult(Result.Ok, new Android.Content.Intent().PutExtra(ResultTextExtra, barcode.RawValue));
            Finish();
            return;
        }
    }

    private void CloseCamera()
    {
        cameraGeneration++;
        captureSession?.Close();
        captureSession = null;
        camera?.Close();
        camera = null;
        cameraSurface?.Release();
        cameraSurface?.Dispose();
        cameraSurface = null;
        openingCamera = false;
    }

    private sealed class CameraStateCallback(QrScannerActivity activity, int generation) : CameraDevice.StateCallback
    {
        public override void OnOpened(CameraDevice camera) => activity.OnCameraOpened(camera, generation);
        public override void OnDisconnected(CameraDevice camera)
        {
            camera.Close();
            if (generation == activity.cameraGeneration) activity.CloseCamera();
        }
        public override void OnError(CameraDevice camera, CameraError error)
        {
            camera.Close();
            if (generation == activity.cameraGeneration) activity.CloseCamera();
            activity.status.Text = "摄像头启动失败。";
        }
    }

    private sealed class CaptureSessionCallback(QrScannerActivity activity, CaptureRequest.Builder request, int generation)
        : CameraCaptureSession.StateCallback
    {
        public override void OnConfigured(CameraCaptureSession session) =>
            activity.OnSessionConfigured(session, request, generation);
        public override void OnConfigureFailed(CameraCaptureSession session)
        {
            session.Close();
            if (generation == activity.cameraGeneration) activity.CloseCamera();
            activity.status.Text = "无法初始化摄像头预览。";
        }
    }

    private sealed class ScanCompleteListener(QrScannerActivity activity, Bitmap bitmap)
        : Java.Lang.Object, Android.Gms.Tasks.IOnCompleteListener
    {
        public void OnComplete(Android.Gms.Tasks.Task task) => activity.OnFrameProcessed(bitmap, task);
    }
}
#endif
