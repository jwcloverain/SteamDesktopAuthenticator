<h1 align="center">
  <img src="https://raw.githubusercontent.com/jwcloverain/SteamDesktopAuthenticator/master/icon.png" height="64" width="64" />
  <br/>
  Steam Desktop Authenticator
</h1>
<p align="center">
  A desktop implementation of Steam's mobile authenticator app.<br/>
  <sup><b>We are not affiliated with Steam in any way!</b> This project is run by community volunteers.
</p>
<h3 align="center">
  <p>You should only use Steam's official mobile app to login to your account. Using SDA or any other tool is dangerous and puts your account at risk.</p>
  <p>WARNING: Recently there have been fake versions of SDA floating around that will steal your Steam account. Never download SDA from any place other than this github repo!</p>
</h3>
<h3 align="center" style="margin-bottom:0">
  <a href="https://github.com/jwcloverain/SteamDesktopAuthenticator/releases/latest">[Download SDA.Next]</a>
</h3>
<p align="center">Supports Windows 10 and later, and Android 7.0 and later.</p>
<br>

**Clicking "Download ZIP" will not work!** This project uses git submodules so you must use git to download it properly. Using [GitHub Desktop](https://desktop.github.com/) is an easy way to do that.

**DISCLAIMER: We provide no support for you when using Steam Desktop Authenticator! This project was made by community volunteers and is not affiliated with Steam. You use this program at your own risk, and accept the responsibility to make backups and prevent unauthorized access to your computer!**

**REMEMBER: Always make backups of your `maFiles` directory! If you lose your encryption key or delete `maFiles` by accident AND you didn't save your revocation code, you are screwed.**

**FINALLY: Using this application is a bad idea, because it COMPLETELY DEFEATS THE PURPOSE of two-factor authentication! If your desktop is infected with a virus, it will be able to hijack the authenticator app and completely subvert the protection. THIS APPLICATION DOES NOT PROTECT YOUR ACCOUNT; IT ONLY ALLOWS YOU TO USE STEAM FEATURES THAT REQUIRE THE AUTHENTICATOR WITHOUT HAVING A PHONE. If you have a phone that supports the Mobile Authenticator, you really shouldn't use this application!**

IF you lost your `maFiles` OR lost your encryption key, go [here](https://store.steampowered.com/twofactor/manage) and click "Remove Authenticator" then enter your revocation code that you wrote down when you first added your account to SDA.

If you did not follow the directions and did not write your revocation code down, you're well and truly screwed. The only option is beg to [Steam Support](https://support.steampowered.com/) and say you lost your mobile authenticator and the revocation code.

## Detailed setup instructions
- Install the [Windows x64 .NET 10 Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0).
- Download the `SDA.Next-<version>-win-x64.zip` asset from the [SDA.Next release](https://github.com/jwcloverain/SteamDesktopAuthenticator/releases/latest).
- Extract the files somewhere very safe on your computer. If you lose the files you can lose access to your Steam account.
- Run `SDA.Next.exe` and click the button to set up a new account.
- Login to Steam and follow the instructions to set it up. **Note: you still need a mobile phone that can receive SMS.**
- You may be asked to set up encryption, this is to make sure if someone gains access to your computer they can't steal your Steam account from this program. This is optional but highly recommended.
- Select your account from the list to view the current login code, and click `Trade Confirmations` to see pending trade confirmations.
- For your safety, remember to get Steam Guard backup codes! Follow [this link](https://store.steampowered.com/twofactor/manage) and click "Get Backup Codes," then print out that page and save it in a safe place. You can use these codes if you lose access to your authenticator.

### Android build

Install the .NET 10 SDK, the `android` workload, JDK 17, and Android SDK Platform 36 with Build Tools 36.0.0. To build an APK for an ARM64 phone, run the following from the repository root.

```sh
dotnet restore SDA.Next/SDA.Next.csproj -p:EnableAndroid=true -p:Configuration=Release -p:RunAOTCompilation=false -p:PublishTrimmed=false -r android-arm64
dotnet publish SDA.Next/SDA.Next.csproj -p:EnableAndroid=true -p:RunAOTCompilation=false -p:PublishTrimmed=false -f net10.0-android -c Release -r android-arm64 --no-restore
```

Install `com.jwcloverain.sdanext-Signed.apk` from `SDA.Next/bin/Release/net10.0-android/android-arm64/publish/`.

### Android release signing

In the GitHub repository, open **Settings → Secrets and variables → Actions** and configure the following values.

| Type | Name | Value |
| --- | --- | --- |
| Secret | `ANDROID_KEYSTORE` | Base64-encoded PKCS#12 (`.p12`) release keystore |
| Secret | `ANDROID_KEYSTORE_PASSWORD` | Password used to open the PKCS#12 file and signing key |
| Variable | `ANDROID_KEY_ALIAS` | Signing key alias |

To copy the Base64 value for `ANDROID_KEYSTORE` to the clipboard on Windows, run the following PowerShell command with the path to your keystore.

```powershell
[Convert]::ToBase64String([IO.File]::ReadAllBytes((Resolve-Path 'release.p12').Path)) | Set-Clipboard
```

Push a new tag in the format `sda-next-v<version>` that matches the version in `SDA.Next/SDA.Next.csproj`. The workflow publishes the signed `SDA.Next-<version>-android-arm64.apk` and Windows ZIP to the same GitHub Release. Release APKs use APK Signature Scheme v2 and v3 and require Android 7.0 (API 24) or later. Use the same release signing key for future APK updates.




If your problem doesn't appear on the list or none of the solutions worked, submit an issue on the issue tracker. When posting logs in an issue, please upload it to some site like [Pastebin](http://www.pastebin.com).
