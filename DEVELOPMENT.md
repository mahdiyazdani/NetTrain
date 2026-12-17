# Developing NetTrain

Everything you need to build, test and release NetTrain. User-facing docs are in [README.md](README.md).

## Project layout

```
src/                      the app (C# 5, .NET Framework 4.x, WinForms)
  Program.cs              entry point, command-line flags, elevation, single instance
  TrayContext.cs          tray icon, timers, wiring between UI and logic
  PopupForm.cs            the flyout (header, menus) and AppList (the animated rows)
  AppController.cs        all state and logic; the UI only calls into this
  Firewall.cs             Windows Firewall COM API (HNetCfg.FwPolicy2) wrapper
  Traffic.cs              per-process byte counting via kernel ETW (TCP/IP + UDP)
  NetTables.cs            socket tables (which process owns which connection), cutting TCP connections
  Networks.cs             current networks (Network List Manager), the primary network traffic goes over
                          (GetBestInterface matched to its NLM name), and USB tethering detection
  Packages.cs             Store app exe path -> package SID
  Usage.cs                session / today / month totals per app and per network, saved to usage-by-network.xml
  Settings.cs             settings.xml
  Startup.cs              "Start with Windows" scheduled task
  TrayPromote.cs          keeps the tray icon out of the ^ overflow (Windows 11)
  Theme.cs                colours, light/dark, icons, byte formatting, easing helpers
  ComUtil.cs              enumerating late-bound COM collections
  SelfTest.cs             --selftest
  Fonts.cs                loads the embedded fonts (GDI+), with Windows fallbacks
  Menus.cs                themed renderer for all menus
  PublicIp.cs             public IP + country lookup, and the flag sprite
  BlockWatch.cs           blocked-attempt events (Security 5157) for the tray flash
  Windows.cs              ThemedWindow base, plus the Data limit, History and Domains windows
  app.ico
LICENSE                   GPL-3.0-or-later
fonts/                    Doto, Space Grotesk, Space Mono (OFL), embedded in the exe
assets/                   flags.png + flags.txt (flag-icons, MIT), embedded in the exe
package/                  what users install: Install.cmd, Uninstall.cmd, install.ps1, uninstall.ps1
test/
  run-tests.ps1           runs --selftest and prints the report
  Start-Sandbox.ps1       opens Windows Sandbox with NetTrain built, tested and running
  sandbox-setup.ps1       runs inside the sandbox
  unit/                   logic tests (no admin, no network)
tools/preview/            renders the flyout on Linux/macOS with Mono, for layout work
tools/icon/               regenerates src/app.ico from the same train drawing the tray icon uses
tools/build-mono.sh       builds the exe on Linux/macOS with Mono
.github/workflows/
  build-and-test.yml      every push and PR: build, unit tests, self-test, install twice, screenshot, uninstall
  release.yml             tag v*: build, test, publish a GitHub Release with the zip
build.cmd                 builds NetTrain.exe
```

## Building

You only need Windows. `build.cmd` uses the C# compiler that ships with Windows (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`), so there's no SDK or Visual Studio to install. It writes `NetTrain.exe` to the repo root and copies it to `package\` for the installer.

That compiler only understands **C# 5**, so the code avoids newer syntax:

- no string interpolation (`$"..."`)
- no `?.`, `nameof`, `=>` members, auto-property initialisers, `out var`, tuples or local functions

The CI build fails if something newer slips in. You can still open the folder in Visual Studio or Rider for editing. Just keep to C# 5, or switch the build to an SDK-style project if you'd rather have modern C# (you'd then need the .NET SDK and NuGet).

Built exes are git-ignored. CI builds them, and releases attach them.

The fonts in `fonts/` and the flag sheet in `assets/` are embedded as resources (`NetTrain.Fonts.*`, `NetTrain.Assets.*`); `build.cmd` and `tools/build-mono.sh` both pass them in. All text in the flyout is drawn with GDI+ (`Txt` in Theme.cs) rather than TextRenderer, because GDI looks fonts up by name and these open fonts don't name themselves consistently.

To regenerate the flags (e.g. after updating flag-icons): `npm install flag-icons @resvg/resvg-js`, render `flags/4x3/*.svg` at 48 px wide, and pack them 20 per row into `assets/flags.png` with the codes in `assets/flags.txt`, in the same order.

## Running from source

Run `NetTrain.exe` after building. It asks for admin rights, which it needs for firewall rules and network tracing. Command-line flags:

| Flag | What it does |
|---|---|
| (none) | start and show the flyout |
| `--tray` | start without showing the flyout (used at sign-in) |
| `--reset [--quiet]` | restore normal internet access and delete all NetTrain firewall rules |
| `--selftest [--trip] [--report file]` | run the self-test |
| `--startup on\|off` | create or remove the "Start with Windows" task |
| `--quit` | ask a running copy to quit quietly (the installer uses this before replacing the exe) |

Starting a second copy just opens the first one's flyout. So does Ctrl+Alt+N.

Where things live:

- Settings and usage history: `C:\ProgramData\NetTrain\settings.xml` and `usage-by-network.xml`
- Firewall rules: all in the group `NetTrain`. List them with `Get-NetFirewallRule -Group NetTrain | ft DisplayName,Action,Direction`, or look in `wf.msc`. Rule names start with `NetTrain block`, `NetTrain trip allow`, `NetTrain trip block`, `NetTrain trip block package` or `NetTrain trip base`.
- Traffic tracing session: `NetTrain-Traffic`. Check it with `logman query -ets`, and stop a leftover one with `logman stop NetTrain-Traffic -ets`.
- Startup task: `NetTrain` in Task Scheduler.

Rules for changes:

- Every firewall rule NetTrain creates must be in the `NetTrain` group, so reset and uninstall can find it.
- Anything that changes the firewall's default outbound action must save the original value first (see `Firewall.EnableTripMode`).
- The on/off switch runs its firewall work on a background STA thread (`AppController.SetTripModeAsync`) so the UI never freezes. `Firewall` keeps one COM object per thread for this. While `Busy` is true, other Trip Mode rule changes are skipped and the checkboxes are inactive. Everything else (checkboxes, Always block, refresh) runs on the UI thread.
- The flyout's look is defined in `Theme` (palette, light and dark), with a cross-fade (`Theme.Blend`) when Windows switches. Keep to the one-accent rule: red only for the switch, downloads, BLOCKED, warnings and checked menu items.
- The public IP lookup runs on the thread pool and never blocks anything. If it fails, the flyout keeps the last known IP, dimmed, and shows no error.
- Domains: the ETW session also enables Microsoft-Windows-DNS-Client. Event 3008 (QueryName, QueryType, QueryOptions, QueryStatus, QueryResults) gives IP to name; the TcpIp/UdpIp events give per-process remote addresses (`IpKey`, whichever end isn't a local address). `AppController.DomainsFor` merges them by name. If DNS-Client can't be enabled, it shows IPs.
- Data limits (`Settings.Limits`) and per-network app lists (`Settings.NetworkAllow`) are keyed by the same network key as usage (`net:<name>` / `tether:<adapter>`). `AppController.TripAllow` always returns the list in force for the current network; `ApplyAllowChange` swaps firewall rules when that changes while the switch is on.
- Traffic is counted per process from ETW Send (upload) and Recv (download) events. Live speeds are smoothed in `AppController.UpdateRates`, then eased again in the UI, so they glide instead of stepping with each ETW flush.

## Testing

| What | Where | Needs |
|---|---|---|
| Unit tests | `test\unit\run-unit-tests.cmd` | nothing |
| Self-test | `test\run-tests.ps1` (add `-IncludeTripMode`) | admin, internet |
| Sandbox | `test\Start-Sandbox.ps1` | Windows Pro/Enterprise/Education with Sandbox enabled |
| CI | `.github/workflows/build-and-test.yml` | a GitHub repo |

**Unit tests** cover logic that doesn't touch Windows: version-folder matching, byte formatting, settings and usage round-trips.

**The self-test** (`SelfTest.cs`) uses the real Windows APIs. It never touches your saved settings (it uses a temp folder) and only adds rules for `curl.exe` and for itself, all removed at the end. It checks:

1. Firewall API access, and that Windows Firewall is on
2. Socket tables and process paths
3. Traffic counting: bytes seen for a curl download, with download and upload counted separately. Also checks that the fonts and flags are embedded, and tries the public IP lookup (a WARN if it fails)
4. Always-block: curl can't connect, then can again
5. Open connections: a slow download is running when the block lands. It must stop over IPv4; IPv6 is a WARN if it keeps going
6. Ongoing UDP: DNS queries from the test process to 1.1.1.1 stop when it's blocked (WARN if not)
7. With `--trip`: curl gets a fake "own allow rule", like an installed app would have, then the switch goes on during a download. The download must stop, curl must not connect, checking curl must let it connect, and switching off must restore the firewall defaults exactly. Every app already running stays allowed, so nothing else is affected.

WARN lines are known Windows limitations, not failures.

**Sandbox:** `Start-Sandbox.ps1` maps this folder read-only into a fresh Windows Sandbox. Inside, it builds from source, runs everything including Trip Mode, installs NetTrain and leaves it running so you can try the UI. Close the sandbox and it's all gone.

**App icon:** `tools/icon/make-icon.sh` (Mono + Python Pillow) redraws `src/app.ico` from `Icons.DrawTrain`, so the exe icon and tray icon always match. It's an original train-front glyph.

**Layout preview** (no Windows needed): `tools/preview/render.sh` renders the flyout off, mid-animation and on using Mono. Fonts and icons differ from Windows; it's for checking layout and animation states.

## Committing to GitHub

First push:

```
git init
git add .
git commit -m "NetTrain: per-app internet switch for Windows"
git branch -M main
git remote add origin https://github.com/<you>/NetTrain.git
git push -u origin main
```

Or with the GitHub CLI: `gh repo create NetTrain --private --source . --push`.

`.gitattributes` keeps `.cmd` and `.ps1` files on CRLF line endings, which Windows scripts need. `.gitignore` keeps built exes and test output out of the repo.

Every push and pull request runs **Build and test on Windows** on GitHub's Windows machines. It's free for public repos and uses Actions minutes on private ones. Open the run to see the self-test reports. The artifacts include the exe, both reports and a screenshot of the flyout. The screenshot step is allowed to fail, because hosted runners don't always have a usable desktop.

## Releasing

1. Bump `AssemblyVersion` and `AssemblyFileVersion` at the top of `src/Program.cs`.
2. Commit, tag and push:
   ```
   git commit -am "Version 1.1.0"
   git tag v1.1.0
   git push && git push --tags
   ```
3. The **Release** workflow builds, runs the unit tests and self-test, and publishes a GitHub Release with `NetTrain-v1.1.0.zip` containing the installer, README and tests.

The exe isn't code-signed, so SmartScreen warns on first run. Signing needs a code-signing certificate. If you get one, sign `NetTrain.exe` in `release.yml` (with `signtool`) before the Package step.

## License

GPL-3.0-or-later, see [LICENSE](LICENSE). Copyright (C) 2026 Mahdi Yazdani. Every source file starts with

```
// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
```

Add the same two lines to new files (`#` in PowerShell and shell scripts, `rem` in .cmd files). Release zips include `LICENSE`, and the tagged source on GitHub is what covers the GPL's "provide the source" requirement for the exe.
