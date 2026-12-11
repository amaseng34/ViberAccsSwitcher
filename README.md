# Viber Accounts Switcher

Switch between multiple **Viber Desktop** accounts on one Windows PC in a single click — no signing out, no QR re-scan, no SMS codes.

![Viber Switcher window](docs/screenshot.png)

> **Tested with Viber Desktop 29.9.1.0** on Windows 11. Other versions that store their data in `%APPDATA%\ViberPC` are expected to work, but have not been verified.

## Why

Viber Desktop supports only one account at a time. If you run several numbers — for example, one per online store — you normally have to sign out and link another account by scanning a QR code every time. Viber Accounts Switcher keeps each account's session separately and swaps in the one you need within a few seconds.

## Features

- Account list with phone numbers and the active account highlighted
- Switch by double-click, from the tray menu, with **Ctrl+Alt+1…9** hotkeys, or via desktop shortcuts
- Add, rename and delete profiles (deleted profiles go to the Recycle Bin)
- Runs in the system tray, optional start with Windows
- Operation log with timing for each switch stage
- A single small `.exe` — no installer, no third-party dependencies

A switch takes about 4 seconds, almost all of which is Viber's own startup time.

## How it works

Viber Desktop keeps all account data (session, chat history, media) in `%APPDATA%\ViberPC`.
The app keeps a separate folder for every account and turns `ViberPC` into an NTFS junction pointing to the active one:

```
%APPDATA%\ViberProfiles\profiles\Store A\   <- account 1 data
%APPDATA%\ViberProfiles\profiles\Store B\   <- account 2 data
%APPDATA%\ViberPC  ->  junction to the active account folder
```

To switch, the app closes Viber, re-points the junction to another profile and starts Viber again — it opens already signed in. No data is copied or moved, so switching is instant regardless of chat history size.

The app does not talk to Viber servers, does not modify Viber itself and sends no data anywhere — it only works with files on your computer.

## Requirements

- Windows 10 or 11
- .NET Framework 4.8 (built into Windows 10 1903+ and Windows 11)
- Viber Desktop installed in the default location (`%LOCALAPPDATA%\Viber`)

## Getting started

1. Download `ViberSwitcher.exe` from [Releases](../../releases) or build it yourself (see below).
2. Put it in any permanent folder and run it.
3. If Viber is already signed in, the app asks you to name that account — it becomes your first profile.
4. Click **+ Add**, enter a name (e.g. your store name) — Viber opens with no account.
5. Scan the QR code with the phone that has the number, just like a normal Viber Desktop setup.
6. Repeat for the other accounts. Each number has to be linked **only once**.

## Usage

| Action | How |
|---|---|
| Switch | double-click / Enter / tray menu / Ctrl+Alt+N / desktop shortcut |
| Add account | **+ Add** button or tray menu |
| Rename | **Rename** button or F2 |
| Delete profile | **Delete** button or Del key (the active profile cannot be deleted) |
| Exit the app | tray icon menu → **Exit** (the window close button minimizes to tray) |

### Command line

```
ViberSwitcher.exe                    open the window (a second launch shows the running one)
ViberSwitcher.exe --tray             start minimized to the tray
ViberSwitcher.exe --switch "Name"    switch to a profile and exit (used by desktop shortcuts)
ViberSwitcher.exe --shortcuts        recreate desktop shortcuts
```

## Important

- **Do not unlink this PC on your phones** (Viber → Settings → Computers and Tablets). Otherwise the saved session becomes invalid and that account has to be linked again.
- **Before uninstalling or reinstalling Viber**, back up `%APPDATA%\ViberProfiles\profiles`: the uninstaller may wipe `ViberPC`, which is the active profile.
- Only one account is open at a time. While an account is inactive, its notifications don't reach the PC (they still arrive on the phone).

## Where data is stored

| Path | Contents |
|---|---|
| `%APPDATA%\ViberProfiles\profiles\` | profile folders |
| `%APPDATA%\ViberProfiles\active.txt` | active profile name |
| `%APPDATA%\ViberProfiles\settings.ini` | app settings |
| `%APPDATA%\ViberProfiles\switcher.log` | operation log |

To remove the app: turn off autostart in its window, then delete the shortcuts and the `.exe`. The `ViberProfiles` folder with your profiles stays — delete it manually if you no longer need those accounts.

## Building from source

Requires the [.NET SDK](https://dotnet.microsoft.com/download) 6 or newer:

```
cd src
dotnet build -c Release
```

Output: `src\bin\Release\net48\ViberSwitcher.exe`.

## License

[MIT](LICENSE)

## Disclaimer

This is an unofficial tool and is not affiliated with Rakuten Viber. "Viber" is a trademark of its respective owner. Use at your own risk; keeping a backup of the profiles folder is recommended.
