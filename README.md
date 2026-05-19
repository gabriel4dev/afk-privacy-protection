# AFK Privacy Protection

Smart-overlay protection for cooperative Moonlight/Sunshine sessions. When you go AFK, blacklisted apps (browsers, password managers, chat clients) get masked by an opaque guardian overlay that absorbs keyboard + mouse input — **without using global keyboard hooks**, so it doesn't trip Anti-Cheat (EAC, Vanguard, BattlEye, etc.).

> Idea original by **gabo**.

---

## Features

- **Smart overlay** anchored to the target window's Z-order. Follows it when it moves, hides with it when minimized, reappears when foregrounded.
- **DPAPI-encrypted PIN** required to disable protection. 4-digit numeric, in-overlay entry plus modal in the console.
- **Inactivity auto-arm** via `GetLastInputInfo` polling (no hooks).
- **Global hotkey** (`Ctrl+Alt+L` by default) to arm protection on demand.
- **Anti Win+D / Win+M**: detects "show desktop" and restores protected windows.
- **Multi-monitor + Per-Monitor V2 DPI** aware.
- **System tray** with state-aware icon (green dot when Protected).
- **Persistent config** (`%APPDATA%\AFKPrivacyProtection\config.json`) for blacklist + inactivity settings.
- **Single-instance enforcement** via named mutex.
- **Auto-update** via [Velopack](https://velopack.io) (GitHub Releases feed).
- **Open Source** — MIT license.

---

## Install

Download `Setup.exe` from the [latest GitHub Release](https://github.com/gabriel4dev/afk-privacy-protection/releases) and run it. Installs to `%LocalAppData%\AFKPrivacyProtection` (no admin needed for install; app self-elevates on launch).

---

## Build from source

Requires:
- .NET 8 SDK
- Windows 10/11 (x64)

```powershell
git clone https://github.com/gabriel4dev/afk-privacy-protection.git
cd afk-privacy-protection
& 'C:\Program Files\dotnet\dotnet.exe' build .\AFKPrivacyProtection.sln -c Debug
```

To run (triggers UAC):
```powershell
Start-Process .\src\AFKPrivacyProtection\bin\Debug\net8.0-windows\AFKPrivacyProtection.exe
```

---

## Release process

Versioning follows [SemVer](https://semver.org/). Major.Minor.Patch.

### One-time setup

1. Create GitHub repo (private or public).
2. Generate a [Personal Access Token](https://github.com/settings/tokens) with scope `repo` (read+write to releases). Save it as `$env:GITHUB_TOKEN`.
3. Update placeholders:
   - `src/AFKPrivacyProtection/Services/UpdateService.cs` — `GitHubRepoUrl` and (for private repos) `GitHubAccessToken`.
4. Install Velopack CLI globally:
   ```powershell
   & 'C:\Program Files\dotnet\dotnet.exe' tool install -g vpk
   ```

### Publishing a new version

1. Bump the version in `src/AFKPrivacyProtection/AFKPrivacyProtection.csproj`:
   ```xml
   <Version>1.0.1</Version>
   <AssemblyVersion>1.0.1.0</AssemblyVersion>
   <FileVersion>1.0.1.0</FileVersion>
   ```

2. Commit + push the version bump.

3. Run the publish script:
   ```powershell
   $env:GITHUB_TOKEN = "ghp_..."
   .\scripts\publish-release.ps1 `
       -Version 1.0.1 `
       -RepoUrl "https://github.com/USER/REPO" `
       -GithubToken $env:GITHUB_TOKEN
   ```

The script:
1. Compiles a single-file self-contained Release binary.
2. Packs it with `vpk` into installer + delta artifacts.
3. Uploads to GitHub Releases tagged `v1.0.1`.

Clients already running v1.0.0 will detect the new version on next startup, download the **delta** (~few MB), and prompt to apply.

### Testing locally before publishing

To verify the Velopack install flow without actually publishing:
```powershell
.\scripts\publish-release.ps1 -Version 1.0.0-test ... # then skip the upload step
```

Or run `vpk pack` manually and inspect `releases/` artifacts.

---

## Architecture

5 implementation phases per the original technical spec:

| Layer | File(s) | Responsibility |
| :--- | :--- | :--- |
| Win32 Interop | `Interop/Win32WindowManager.cs` | All P/Invoke signatures, helpers, constants |
| Window Monitor | `Services/WindowMonitorService.cs` | `SetWinEventHook` listening to `EVENT_SYSTEM_FOREGROUND` + `EVENT_OBJECT_LOCATIONCHANGE` |
| Overlay | `Views/GuardianOverlayView.xaml` | Borderless TOPMOST window with gargoyle image, inline PIN entry |
| Coordinator | `Services/OverlayCoordinator.cs` | One overlay per protected hWnd, foreground-anchored Z-order, anti-Win+D, 500ms sweep |
| State Machine | `Services/AfkStateMachine.cs` | `Normal ↔ Protected` transitions; PIN-gated exit |
| Auth | `Services/SecurityService.cs` | DPAPI-encrypted PIN with SHA-256 + timing-safe verification + 5-fail backoff |
| Triggers | `Services/InactivityMonitor.cs`, `Services/HotkeyService.cs` | Auto-arm via idle polling; global hotkey via `RegisterHotKey` |
| Persistence | `Services/AppConfigRepository.cs` | JSON config in `%APPDATA%`, atomic writes |
| Tray | `Services/TrayService.cs` | NotifyIcon with state-aware icon + menu |
| Logging | `Services/FileLogger.cs` | Rotating log file (1 MB, 1 archive) |
| Updates | `Services/UpdateService.cs` | Velopack `UpdateManager` + GitHub Releases feed |

### Critical security constraint

**Never** use `WH_KEYBOARD_LL` / `WH_MOUSE_LL` / any global low-level hooks. Anti-Cheat systems (EAC, Vanguard, BattlEye) flag them. All input absorption is done via overlay window + `AttachThreadInput` focus claiming.

---

## License

MIT — see [LICENSE.txt](LICENSE.txt).

Copyright © 2026 AFK Privacy Protection contributors.
