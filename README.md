# Riot Account Switcher

A tray app (the red ⇄ icon by the clock). Click it, pick an account, and it signs the Riot Client into that account.

## Setup
1. Run `RiotSwitcher.exe`. The first time, the **Manage accounts** window opens. Add each account with a nickname, username and password.
2. Tick **Start with Windows** if you want it there all the time.
3. On Windows 11 the icon may be hidden under the `^` arrow. Drag it onto the taskbar, or turn it on in Settings > Personalization > Taskbar > Other system tray icons.

## What a click does
1. Closes the Riot Client, plus League or VALORANT if they're open. It asks first if a game is running.
2. Deletes the saved "stay signed in" session so the client opens on the login screen.
3. Starts the Riot Client and waits for its window, then waits the number of seconds you set (default 6).
4. Types the username, Tab, the password, then Enter. Before every keystroke it checks the Riot Client still has focus. If you click somewhere else, it stops so your password can't go into another window.

If it starts typing before the login form has loaded, raise the wait time in Manage accounts. If Riot shows a captcha or asks for a 2FA code, you finish that step yourself.

## Where things are stored
`%APPDATA%\RiotSwitcher\accounts.dat` is encrypted with Windows DPAPI. Only your Windows user on this PC can decrypt it. `settings.ini`, next to it, holds the wait time, the client path and the last account used.

## Rebuilding
Run `build.cmd`. It uses the C# compiler that comes with Windows, so you don't need to install anything.
