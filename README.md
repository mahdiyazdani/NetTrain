# NetTrain

By Mahdi Yazdani

A TripMode-style internet switch for Windows, with a look inspired by Nothing OS. It sits on the taskbar, shows how much data each app has used, and when you flip it on, only the apps you've checked can use the internet. Everything else is blocked, including background stuff like updaters, cloud sync and Windows Update.

You can also block a single app permanently, whether the switch is on or off (right-click a row > Always block).

## Install

Download the zip from [Releases](../../releases) (or build it yourself, see [DEVELOPMENT.md](DEVELOPMENT.md)), unzip it, then:

1. Double-click **Install.cmd** and accept the admin prompt.
2. It asks whether NetTrain should start when you sign in. Press Enter for yes.
3. Windows SmartScreen will probably warn you, because the exe isn't code-signed. Click **More info > Run anyway**.

Install copies it to `C:\Program Files\NetTrain` and adds a Start menu shortcut.

**Updating:** run the new **Install.cmd** over the old one. It closes the running copy cleanly, replaces it, and keeps your checked apps, usage history and startup choice.

**Uninstalling:** **Uninstall.cmd** removes the app, its startup task and every firewall rule it made.

To skip the startup question, run `install.ps1 -Startup` or `install.ps1 -NoStartup`.

Requirements: Windows 10 or 11 (64-bit), .NET Framework 4.7.2+ (built in since Windows 10 1803), Windows Firewall turned on, and an administrator account.

## Using it

Open it by clicking the train icon on the taskbar, or press **Ctrl+Alt+N** from anywhere. Like TripMode, the icon matches your taskbar (white or black): dimmed when NetTrain is off, full strength when it's on, and it flashes red when a blocked app tries to connect. On Windows 11 the icon is kept visible on the taskbar instead of hidden behind the `^` arrow. Turn that off in the "⋯" menu if you'd rather tuck it away.

- **Switch (top left):** on means only checked apps can connect. The checkboxes only appear while it's on, because that's the only time they do anything. The switch moves the moment you click it; the firewall work happens in the background, and it stays locked for a moment afterwards so rapid clicks can't pile up.
- **Each app:** live download (↓) and upload (↑) speed next to the name, and a dotted bar with the data it used. Right-click for the split between downloaded and uploaded.
- **Public IP (top):** your public IP with a small country flag. Click it to copy. You get a notification when you move to a different network or country, for example when a VPN connects. Small shuffles within your ISP's block (`94.156.65.86` to `94.156.65.71`) just update quietly. Turn it off in the "⋯" menu.
- **Blocked attempts:** while the switch is on, the tray icon flashes and the app's row pulses a red dot each time a blocked app tries to connect. Turn it off in "⋯ > Settings".
- **List order:** allowed apps that are using the internet right now sit at the top, busiest first (an app stays there for 10 seconds after its traffic stops, so the list doesn't jump around). Blocked apps that tried to connect in the last 2 minutes come next, newest attempt first. Everything else follows by data used. The order holds still while your pointer is over the list.
- **Total, period and network:** data used, counted separately for each network (Wi-Fi name, or USB tethering). By default it shows the network you're on right now, so switching Wi-Fi switches the numbers too. Click the label to pick Live monitor (busiest apps right now at the top), This session (since you last turned it on), Today or This month, and to see All networks or any network you've used before. Your choices are remembered, and Today and This month survive restarts. If you're on Wi-Fi and Ethernet at the same time, usage counts toward whichever one Windows uses for internet traffic. Wi-Fi networks go by their real name (SSID), so it doesn't matter when Windows starts calling "ID97" "ID97 3". If Windows won't share the SSID (Windows 11 may want location access for that), NetTrain drops the number Windows added instead.
- **Notifications:** a Windows notification each time it turns on or off, by hand or automatically. None while the flyout is open, since you can already see what changed. Turn them off in the "⋯" menu. Focus assist / Do not disturb can hide them.
- **⋯ menu:**
  - Show all running apps (not only the ones using the network)
  - Turn on automatically on a chosen Wi-Fi network, or when tethering a phone over USB. Connect to the Wi-Fi, then pick it here. It turns on when you join one of your chosen networks and off again when you move to any other, unless you turned it on by hand.
  - Add an app by hand
  - Show my public IP
  - Settings: start with Windows, keep the icon visible, notifications (on/off and IP changes), flash on blocked attempts
  - Restore normal internet access
  - Quit
- **Right-click a row:** downloaded/uploaded totals, Domains, Always block, show in folder, forget the app. Forget removes the app's rules and history and hides it until it uses the network again. An Undo bar appears at the bottom for a few seconds (Ctrl+Z works too).

It follows Windows' light or dark mode (Settings > Personalization > Colors) and cross-fades when you switch.

### Data limits, per-network apps, history and domains

- **Data limit:** "⋯ > Set a data limit for 'My Hotspot'" sets a cap per day or per month for the network you're on. You get a notification at 80%. At 100% NetTrain turns on, so only checked apps can connect, until you leave that network or the period ends. While you're looking at that network, the header shows "58% OF 10 GB" and the dotted line under it fills up (red from 80%).
- **Separate checked apps per network:** "⋯ > Separate checked apps for 'My Hotspot'" gives that network its own list, starting as a copy of the shared one. When you switch networks NetTrain switches lists, and if it's on, it swaps the firewall rules to match.
- **History:** "⋯ > History..." shows daily usage for the last 30 days as dotted columns, for all networks or one. Hover or click a day to see its total and top apps.
- **Domains:** right-click an app and pick "Domains..." to see which servers it talked to since NetTrain started, and how much data went to each. Names come from Windows' own DNS lookups as they happen, so nothing extra is sent. An address with no known name shows as a grey IP. Click a row to copy it.

If something needs your attention (Windows Firewall is off, or a firewall rule lets every app out), a warning line appears at the bottom of the flyout.

While the flyout is open it updates every second. Bars, numbers and rows animate smoothly. Rows don't reorder while your pointer is over the list, so nothing moves out from under a click.

If you quit while it's on, it asks whether to turn it off first. If you leave it on, unchecked apps stay blocked until you open NetTrain and turn it off.

**If something misbehaves:** unexpected errors are written to `C:\ProgramData\NetTrain\errors.log` instead of popping up a crash dialog. Include that file when reporting a bug.

**If you lose internet and can't tell why:** "⋯ > Restore normal internet access". If the app won't open, run this in an admin terminal:

```
"C:\Program Files\NetTrain\NetTrain.exe" --reset
```

## What NetTrain sends, and what it changes

The only network requests NetTrain makes are for the public IP display: `api4.ipify.org` (or `api64.ipify.org`) for the IP, then `api.country.is` (or `ipinfo.io` as a fallback) for the country. That's about 1 KB, when the network changes and every 5 minutes. While the switch is on, NetTrain allows itself through so this keeps working. Turn it off with "⋯ > Show my public IP" and it sends nothing at all.

For the blocked-attempt flash, NetTrain turns on Windows' failure auditing for "Filtering Platform Connection" while the switch is on, if it wasn't on already. Windows then logs blocked connections to the Security event log. NetTrain turns it back off when you switch off, quit, reset or uninstall.

## How reliable the blocking is

New connections from an unchecked app are refused by Windows Firewall itself. That includes apps and Store apps that installed their own "allow" rules: those get an explicit block the moment you turn the switch on, and again whenever new firewall rules show up. The rules stay in place if NetTrain crashes or the PC restarts, so it fails closed.

Connections that are already open when you block an app:

- **IPv4 TCP** (most web traffic) is cut immediately.
- **IPv6 TCP and UDP** (video calls, HTTP/3). Windows has no call to reset these. They may stop right away, or keep going until the app reconnects. The self-test measures this on your machine and reports it as a WARN instead of guessing.

What NetTrain can't override:

- **Firewall rules that allow any app out** (no program set). Rare, but if you have one, Windows lets that traffic through. The self-test lists any it finds.
- **A third-party firewall** that replaces Windows Firewall, or a **work PC** where company policy ignores local firewall rules.

Other things to know:

- All Windows services share one row, "Windows services". Leave it unchecked to stop Windows Update and the like while the switch is on.
- Apps built on WebView2 (new Teams, new Outlook, widgets) also need **Microsoft Edge WebView2** checked.
- LAN traffic is blocked too, same as TripMode on the Mac.

## Testing it on your PC

Before relying on it, run the self-test from the unzipped folder (it asks for admin):

```
powershell -ExecutionPolicy Bypass -File .\test\run-tests.ps1 -IncludeTripMode
```

It takes about a minute and prints PASS, FAIL or WARN for each check. Your other apps stay online throughout. Only the test's own `curl.exe` gets blocked, a few seconds at a time. Quit NetTrain from the tray first, or the Trip Mode part is skipped.

For a fully throwaway environment, use Windows Sandbox: `test\Start-Sandbox.ps1` (from the source code, since it builds inside the sandbox). Details on every test are in [DEVELOPMENT.md](DEVELOPMENT.md#testing).

## Credits

- Fonts (SIL Open Font License): [Doto](https://github.com/oliverlalan/Doto), [Space Grotesk](https://github.com/floriankarsten/space-grotesk), [Space Mono](https://github.com/googlefonts/spacemono). See `fonts/`.
- Country flags (MIT): [flag-icons](https://github.com/lipis/flag-icons). See `assets/flags-LICENSE.txt`.
- The look is inspired by Nothing OS. NetTrain isn't affiliated with Nothing and doesn't use their fonts or logos.

## License

Copyright (C) 2026 Mahdi Yazdani

NetTrain is free software under the [GNU General Public License v3.0 or later](LICENSE). You can use, change and share it. If you distribute a modified version, it has to be under the same license, with its source code available.
