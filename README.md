# Skua-NoFlash

A Flash-free Windows build of [Skua](https://github.com/auqw/Skua), powered by the
[Seraph](https://github.com/Ezzeldeen2006/seraph) Node bridge instead of the Adobe Flash
ActiveX control.

This fork keeps Skua's WPF UI and script engine, replaces the embedded Flash player with a
WebView2 canvas plus a local Node bridge, and packages everything as a portable Windows zip.

## Download / run

1. Download `Skua-NoFlash-win-x64-portable.zip` from the latest GitHub Release.
2. Extract it anywhere (no installer required).
3. Run `Skua.App.WPF.exe`.

The zip is self-contained for normal use:

- .NET 10 runtime is published self-contained (`win-x64`).
- A portable `node/node.exe` is bundled and discovered automatically.
- `seraph/app/wpf-bridge.js` and its runtime files sit next to the executable.
- `WebView2Loader.dll` is the x64 build; the Microsoft Edge WebView2 Runtime must be
  installed on Windows (it is present on current Windows 10/11 systems).

## How it works

- `Skua.WPF/UserControls/HeadlessCanvasView.xaml` hosts a WebView2 canvas.
- `Skua.WPF/Flash/HeadlessBridgeClient.cs` starts `node seraph/app/wpf-bridge.js` and speaks
  line-delimited JSON over stdin/stdout.
- `seraph/app/lib/net/headless.js` speaks the AQW socket protocol; `seraph/app/lib/skua/`
  provides the Skua-facing engine and SWF-world compatibility layer.
- Script fixes live in `seraph/app/script-fixes/`.

## Credits

This project would not exist without the upstream projects:

- **Skua** — [auqw/Skua](https://github.com/auqw/Skua) — the original Windows client,
  UI, script engine, and Skua.Core. Upstream credits include Breno Henrike, SharpTheNightmare,
  Lord Exelot, Tato, the Skua Heroes, and the Skua community.
- **Seraph** — [Ezzeldeen2006/seraph](https://github.com/Ezzeldeen2006/seraph) — the headless
  Node/AQW bridge and script compatibility layer. Seraph is MIT licensed; see
  `seraph/LICENSE` in the portable package.
- **Skua scripts** — [auqw/Scripts](https://github.com/auqw/Scripts).

Skua-NoFlash only contains the integration changes needed to run Skua without Flash. All
upstream code remains the property of its respective authors.

## Build from source

Requirements:

- Windows
- .NET 10 SDK
- Node.js 22+ (only needed when running from a source checkout; the portable release bundles it)

```powershell
git clone https://github.com/Seyfullahkurt9/Skua-NoFlash.git
cd Skua-NoFlash
git clone https://github.com/Seyfullahkurt9/seraph-wpf-bridge.git seraph
git checkout headless
dotnet build Skua.App.WPF/Skua.App.WPF.csproj -c Release
```

For a source checkout, place the Seraph bridge at `seraph/app/wpf-bridge.js` next to the
Skua checkout, or set `SERAPH_BRIDGE_JS` to its full path.

WebView2 is restored from NuGet (`Microsoft.Web.WebView2`) on clean clones. If a local
`Skua.WPF/Lib/WebView2/` SDK is present, it is used automatically for offline builds; override
with `-p:UseLocalWebView2=false`.

### Portable publish

```powershell
dotnet publish Skua.App.WPF/Skua.App.WPF.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:SkuaPortable=true -p:UseLocalWebView2=false `
  -o artifacts/portable
```

`SkuaPortable=true` skips the legacy Release PreBuild/PostBuild steps (FFDec copy, exe rename,
`Assemblies` reshuffle) so the output stays flat and the executable remains
`Skua.App.WPF.exe`.

## Automated builds and upstream sync

- `.github/workflows/release-portable.yml` builds the self-contained portable zip on tags,
  manual runs, and pushes to `headless`. It verifies the executable, x64 WebView2 loader, and
  Seraph bridge are present, then uploads the artifact and publishes a GitHub Release.
- `.github/workflows/sync-upstream.yml` checks `auqw/Skua` for new commits, attempts a merge on
  a `sync/upstream-<sha>` branch, and opens a pull request (or a conflict issue) instead of
  force-pushing broken code.
- The Seraph fork has a matching sync workflow that watches the upstream files used by the
  WPF bridge.

## Disclaimer

Skua-NoFlash is an unofficial third-party client for AdventureQuest Worlds. Use it at your own
risk and follow Artix Entertainment's Terms of Service. This project is not affiliated with or
endorsed by Artix Entertainment, the Skua maintainers, or the Seraph maintainers.
