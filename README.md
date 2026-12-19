# Proled

![Proled](PROLED%20Readme%20image.jpeg)

A small Windows tray app for OLED burn-in protection.

Right-click the tray icon and choose **DisplaySaver** to cover the selected
monitor with static black. No mouse jiggle and no keep-alive, so Windows
still powers the display off after its normal idle timeout.

Move the mouse or press any key to dismiss.

## Features

- Covers only the selected monitor (default: primary) — other monitors are untouched
- Static black only; no input synthesis
- Screensaver is suppressed while shielded and restored when the shield closes
- Optional: start with Windows

## Build

Requires the .NET 8 SDK.

```powershell
dotnet publish -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -o publish
```

Then run `publish\Proled.exe`. It lives in the tray — no window opens.
