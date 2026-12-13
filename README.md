# NetworkMonitor for Windows

A .NET 8 WPF desktop port inspired by [Kevin Abou Hanna’s NetworkMonitor for macOS](https://github.com/kevinabouhanna/NetworkMonitor). It watches local network usage and keeps running in the Windows notification area.

## Run

- Use the **win-x64** ZIP on Windows 10 version 2004 or newer, Windows 11, or Windows Server 2022 with Desktop Experience. Extract it and run `NetworkMonitor.exe`. The self-contained build does not need a separate .NET installation. It is not code-signed.
- **Run as administrator** to enable kernel ETW per-app byte attribution and change Windows Firewall rules. Adapter totals, connection snapshots, and history work without elevation, subject to process visibility.
- Closing the window hides it; monitoring continues. Click the notification-area icon to reopen the window, hover for live rates, or right-click and choose **Quit** to exit. Windows may put the icon in its overflow menu.

## Features and Windows differences

| View | What it does |
| --- | --- |
| **Today** | Shows live download/upload rates for active non-loopback adapters and across those adapters, plus today’s attributed per-app totals. Adapter counters include local and VPN traffic and can count traffic at multiple layers. ETW counts TCP/UDP events, not every protocol or exact billing bytes; PID mapping is best-effort. |
| **Usage History** | Filter Today, 7 days, 30 days, or 365 days by adapter combination and switch between device totals and per-app totals. View a daily chart or export CSV. Only traffic observed while the app is running is recorded. |
| **Connections** | Refresh and filter IPv4/IPv6 TCP connections/listeners and UDP bindings by process, PID, protocol, address, or state. UDP owner tables report bound endpoints, not remote peers. |
| **Firewall** | Block an executable’s outbound traffic across Windows Firewall profiles. **Unblock** removes only this app’s own block; it does not override administrator or third-party policy. Rules persist after quitting. Unblock entries before deleting the app if you no longer want them. |
| **Network** | **Hotspot mode** follows Windows' connection cost, always protects, or is off. Protection prevents NetworkMonitor’s speed test; it does not change the Windows metered setting or pause other apps or Windows Update. If Windows cannot identify cost, choose **Always protect** to prevent tests. |
| **Speed Test** | On-demand HTTP latency and bounded download/upload estimates using Cloudflare. One run uses about 12 MB and sends no usage history. Results are relative to the endpoint and route, not the adapter’s maximum speed. |

This is not full feature parity with the Mac app. It does not implement internet-only accounting, company/country maps, per-destination rules or ask prompts, system-wide ad/tracker/malware filtering, automatic login launch, or in-app updates. For browser ad blocking, the original project’s [unpacked Chromium extension](https://github.com/kevinabouhanna/NetworkMonitor/tree/main/Extension/Chrome) runs independently; the Mac native messaging bridge is not ported.

Usage and hotspot preferences stay in `%LOCALAPPDATA%\NetworkMonitor-Windows`. History keeps about one year of hourly device and app totals, using adapter labels and app names; it does not persist remote addresses or executable paths. Delete the data directory after exiting to clear the history and preferences. No telemetry is sent.

## Build and test

Install the x64 **.NET 8 SDK** on Windows, then run from the repository root:

```powershell
dotnet build NetworkMonitor.sln
dotnet test NetworkMonitor.sln
dotnet run --project NetworkMonitor.App
dotnet publish NetworkMonitor.App -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:DebugType=None -o artifacts/win-x64
Compress-Archive -Path artifacts/win-x64/NetworkMonitor.exe, LICENSE, NOTICE -DestinationPath artifacts/NetworkMonitor-Windows-win-x64.zip
```

The xUnit suite tests adapter sampling, ETW attribution, history and CSV, IPv4/IPv6 TCP and UDP ownership, the Windows connection-cost API, firewall rule ownership, and the speed-test protocol with a controlled HTTP handler. Kernel ETW and the isolated Windows Firewall integration test require an elevated test shell.

## License

Apache License 2.0. See [LICENSE](LICENSE) and [NOTICE](NOTICE) for upstream attribution.
