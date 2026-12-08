#if ANDROID
using Android.App;
using Android.Runtime;
using Avalonia.Android;

namespace SdaNext;

[Application]
public class MainApplication(nint handle, JniHandleOwnership ownership)
    : AvaloniaAndroidApplication<App>(handle, ownership)
{
}
#endif
