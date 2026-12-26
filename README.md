<p align="center"><img src="deskcomb-logo.png" width="140" alt="DeskComb logo: a honeycomb cell holding a monitor"></p>

<h1 align="center">DeskComb</h1>

<p align="center">A second desktop for your swarm. Free.</p>

DeskComb opens a second Windows desktop on the same PC. Your Bee Swarm Simulator macro can run there while you keep using your own mouse and keyboard.

> **Early prototype.** On our test PC with Windows 11 Home, a macro ran on the second desktop for 11 hours without a crash. It hasn't been tested on other PCs yet. If something doesn't work on your PC, please [open an issue](#found-a-problem).

![The DeskComb start screen, with picture sizes, a large Open button and a list of checks](docs/start-screen.png)

## What it does

- Uses child sessions, a feature built into Windows. It does not change or inject anything into the game.
- Lets you pick the picture size, from 800 × 600 to 1600 × 900.
- Shows how much CPU and memory the game uses, next to everything else on the second desktop.
- Shrinks to a corner and stays on top of other windows instead of minimizing, because Windows can stop drawing a minimized session.
- Hide takes DeskComb off the screen while the second desktop keeps running. To bring it back, click it on the taskbar or press Ctrl+Alt+Home.
- Asks before closing, so a second desktop is never left running by accident.
- Can keep the PC awake while the second desktop is open. The screen can still turn off.
- Keeps your startup apps off the second desktop, to save memory.
- Made for the keyboard, screen readers, larger text and Windows contrast themes too. Contrast themes still need testing.

## What you need

- Windows 10 or 11. Microsoft supports this kind of feature on Pro, Education and Enterprise. Windows Home is not officially supported, but DeskComb has worked on one Home PC.
- Admin permission once, to turn on second desktops in Windows. DeskComb itself runs without admin.
- The password of your Windows account. Windows may ask for it even if you normally use a PIN, face or fingerprint.

Only one second desktop can be open at a time.

### Startup apps

Apps that start with Windows would normally open on the second desktop too. **Skip startup apps there** is on by default and keeps them off a new second desktop. It doesn't change your own startup settings. Some programs start in other ways and may still open.

Windows can't always run the same Microsoft Store app on both desktops. If Spotify or Teams closes, or shows "Windows cannot access the specified device, path, or file", use that app on one desktop only. The desktop that opens it first keeps it, so close it there before opening it on the other one.

Windows' own "Resume" feature can show the same message when the second desktop opens, with `CrossDeviceResume` in the title. It does no harm: press OK.

### Locking your PC

Wait about two minutes after the second desktop opens before you lock your PC. Windows is still setting up its own Start menu and search there. On our test PC, the lock screen came up black once, when we locked it about a minute after opening. Locking later has worked every time so far.

## Build it

There is nothing to install. The compiler comes with Windows, as part of .NET Framework 4.8.

1. Download or clone this repository.
2. Run `build.bat`.
3. Open `DeskComb.exe`.

DeskComb is not code-signed yet, so Windows or your antivirus may warn you about it or block it. See [If your antivirus blocks DeskComb](#if-your-antivirus-blocks-deskcomb). All the code is in one file, [`DeskComb.cs`](DeskComb.cs), so you can read it before you build it.

## If your antivirus blocks DeskComb

This can happen. McAfee deleted a test version as soon as it was opened, and did not say why. DeskComb is new and unsigned, and it does a few things that antivirus programs watch for:

- If you choose the PIN option, it asks for your Windows password and saves it, encrypted, on your PC.
- It keeps startup apps off the second desktop.
- It opens a Remote Desktop connection to your own PC.

You don't have to take our word for it. You can read the code in [`DeskComb.cs`](DeskComb.cs), build it yourself, or wait for a signed version. DeskComb never changes your antivirus settings, and you never need to turn your antivirus off.

If you decide to trust it, allow only this one file:

1. If you downloaded `DeskComb.exe`, get it only from this repository's Releases page or from [our itch.io page](https://inklaxi.itch.io/deskcomb). Open PowerShell in its folder and run `Get-FileHash .\DeskComb.exe`. The result must match the SHA-256 listed with that release. **If it doesn't match, delete the file and don't allow it.**
2. Add `DeskComb.exe` to your antivirus exclusions. Choose the file, not the whole folder. Menu names can differ between versions.
   - **McAfee:** My Protection > Real-Time Scanning > Excluded Files > Add file.
   - **Windows Security:** Virus & threat protection > Manage settings > Exclusions > Add or remove exclusions > Add an exclusion > File.
3. Check the SHA-256 again whenever you download a new version. If you stop using DeskComb, remove the exclusion.

Your antivirus may no longer check a file you exclude, so only do this if you are comfortable with it. Reporting the block to your antivirus company as a false alarm helps everyone.

## Your password

Opening the second desktop means signing in to Windows again. There are three ways, and DeskComb tries the first one by itself:

1. **Automatic.** If you started Windows with your password, Windows reuses that sign-in and asks for nothing. This does not work if you started Windows with a PIN, because then Windows has no password to reuse. Locking and unlocking the PC does not change that. Signing out and back in with your password does.
2. **The Windows sign-in.** You type your password in the official **Windows Security** window each time. DeskComb does not see it.
3. **Your PIN (optional).** Choose **Use my PIN next time** and type your password once (the password, not your PIN). From then on, your PIN, face or fingerprint is enough. DeskComb only offers this if Windows Hello is set up.

### What happens to a saved password

DeskComb doesn't see or save your password unless you choose the PIN option. If you do:

- DeskComb encrypts it with a Windows Hello key. Windows asks for your PIN, face or fingerprint every time before that key works.
- The encrypted password stays on your PC, in the registry under `HKEY_CURRENT_USER\Software\DeskComb`. DeskComb never sends it anywhere.
- DeskComb sees the password for a moment when you save it and each time you open the second desktop, because it has to pass it to Windows. As with any program, malware already running on your PC could try to read it at that moment.
- **Forget it** on the start screen deletes the password and its key.

The code for this is the `SavedSignIn` class in [`DeskComb.cs`](DeskComb.cs).

### Windows refuses the right password (code 2055)

This can happen if you always sign in with a PIN, face or fingerprint, or if you changed your Microsoft password recently. These steps fixed it on one PC:

1. In **Settings > Accounts > Sign-in options**, turn off "For improved security, only allow Windows Hello sign-in for Microsoft accounts on this device". Your PC will then accept your password as well as your PIN.
2. Sign out of Windows, then sign in once with your Microsoft password instead of your PIN.
3. Open DeskComb and try again.

## Command line

| Command | What it does |
| --- | --- |
| `DeskComb.exe` | Opens the start screen |
| `DeskComb.exe 1280 720` | Opens the second desktop straight away at that size |
| `DeskComb.exe --enable` | Turns on second desktops in Windows (run as admin) |
| `DeskComb.exe --disable` | Turns them off again (run as admin) |

While the second desktop is open, **Ctrl+Alt+Home** jumps back to DeskComb's buttons.

## Remove DeskComb

1. If you saved your password, press **Forget it** on the start screen.
2. If nothing else on your PC uses second desktops, press **Turn off**.
3. Delete `DeskComb.exe`, and remove it from your antivirus exclusions if you added it there.

Your two choices on the start screen stay in the registry under `HKEY_CURRENT_USER\Software\DeskComb`. You can delete that key too.

## Found a problem?

Open an issue and include your Windows edition and the code DeskComb showed. Never post passwords, PINs or email addresses.

## License

Copyright (C) 2026 Inklaxi. [GPL-3.0](LICENSE). You can use, change and share DeskComb. If you share a changed version, it has to stay open source under the same license.

---

Not affiliated with Bee Swarm Simulator.
