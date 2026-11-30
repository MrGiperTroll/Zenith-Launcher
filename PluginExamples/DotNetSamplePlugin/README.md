# DotNetSamplePlugin

Minimal example of a managed `.NET` (`.dll`) plugin for ZenithLauncher.

## Features Demonstrated
- `[ZenithPlugin]` static attribute metadata inspected passively before trust approval.
- `IZenithPlugin` lifecycle, pre-launch hook (`OnBeforeGameLaunchAsync`), declarative settings (`SettingsSchema`), and profile context action (`ProfileActions` / `OnProfileActionAsync`).
- `ICustomSettingsViewPlugin` custom Avalonia settings panel using ZenithLauncher dynamic theme resources (`CardAltBrush`, `BorderDarkBrush`, `TextPrimaryBrush`, `TextSecondaryBrush`, `AppFontFamily`).

## Build
```sh
dotnet build DotNetSamplePlugin.csproj -c Release
```

The compiled output `bin/Release/net10.0/DotNetSamplePlugin.dll` can be installed manually via **Settings -> Plugins (Beta) -> Install from file** or copied into `%AppData%/.zenith/plugins/`.
