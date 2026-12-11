<div align="center">

<img src="docs/install.png" width="380" alt="Riot Account Switcher installer">

# Riot Account Switcher

**Switch between your Riot accounts with one click, right from the Windows tray.**

[![Download for Windows](https://img.shields.io/badge/Download_for_Windows-e63946?style=for-the-badge&logo=windows&logoColor=white)](https://github.com/gilbertlieb/riot-account-switcher/releases/latest/download/RiotAccountSwitcher.exe)

One small file · no admin rights needed · Windows 10 and 11

</div>

---

## Get started (2 minutes)

1. **[Download RiotAccountSwitcher.exe](https://github.com/gilbertlieb/riot-account-switcher/releases/latest/download/RiotAccountSwitcher.exe)** and open it.
2. Windows might say **"Windows protected your PC"**. That's normal for small apps that aren't from a big publisher. Click **More info**, then **Run anyway**.
3. Click **Install**. It installs for your Windows user only, adds itself to the Start menu and, if you leave the switch on, starts with Windows.
4. Click **+ Add account** and add each Riot account: a nickname, your Riot username and your password.
5. Done. Click the **red ⇄ icon** by the clock, pick an account, and it signs you in.

> **Can't see the icon?** On Windows 11 it may be hidden under the **^** arrow on the taskbar. Drag it out onto the taskbar to keep it one click away.

<p align="center">
  <img src="docs/menu.png" width="240" alt="Tray menu">
  &nbsp;&nbsp;
  <img src="docs/manage.png" width="380" alt="Manage accounts window">
</p>

## What happens when you pick an account

1. It closes the Riot Client, plus League or VALORANT if they're open. It asks you first if a game is running.
2. It signs out the account that was logged in.
3. It opens the Riot Client and types in the username and password for the account you picked.

**Keep your hands off the keyboard for a few seconds while it types.** If you click into another window, it stops typing right away, so your password can't end up anywhere else.

## Questions

<details>
<summary><b>Is my password safe?</b></summary>

Your accounts are saved on your own PC only, encrypted with Windows' built-in protection (DPAPI). Only your Windows user on that PC can unlock them. Nothing is ever sent anywhere: the app has no internet code at all, and the full source code is in this repo.
</details>

<details>
<summary><b>It started typing before the login screen appeared</b></summary>

Open **Manage accounts** from the tray icon and raise **Wait before typing** (the − / + buttons) to 8–10 seconds.
</details>

<details>
<summary><b>Riot asked for a captcha or a 2FA code</b></summary>

That's Riot's own security check. Finish it yourself in the Riot Client, and you'll be signed in as normal.
</details>

<details>
<summary><b>My antivirus flagged it</b></summary>

Some antivirus tools are wary of small, unsigned apps that type into other windows. That's exactly what this app does: it types your login into the Riot Client. You can read every line of the source in <code>RiotSwitcher.cs</code>, or build it yourself (see below).
</details>

<details>
<summary><b>How do I update it?</b></summary>

Right-click the tray icon and choose **Exit**. Then download the latest version from the button above, open it and click **Install**. Your saved accounts stay where they are.
</details>

<details>
<summary><b>How do I uninstall it?</b></summary>

Open **Manage accounts** and click **Uninstall** in the bottom-left corner. That removes the app, its Start menu entry and your saved accounts.
</details>

## Build it yourself

You don't need to install anything: Windows already includes the compiler. Download or clone this repo and double-click **`build.cmd`**. It creates `RiotAccountSwitcher.exe` next to it.

Command-line options: `--install` (add `--no-startup` to skip starting with Windows), `--uninstall` and `--show` (open the window on launch).

---

<sub>Not affiliated with or endorsed by Riot Games. "Riot Games", "League of Legends" and "VALORANT" are trademarks of Riot Games, Inc.</sub>
