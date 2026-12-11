// Riot Account Switcher - a system-tray app that signs the Riot Client into one of
// several saved accounts with one click.
//
// Build with build.cmd (uses the C# compiler that ships with Windows, no installs needed).
// Passwords are stored encrypted with Windows DPAPI, tied to your Windows user account.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("Riot Account Switcher")]
[assembly: AssemblyProduct("Riot Account Switcher")]
[assembly: AssemblyDescription("Switch between Riot accounts from the system tray")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]
[assembly: AssemblyInformationalVersion("1.0.0")]

namespace RiotSwitcher
{
    // ------------------------------------------------------------------ data

    class Account
    {
        public string Label = "";
        public string Username = "";
        public string Password = "";
        public string Display { get { return string.IsNullOrEmpty(Label) ? Username : Label; } }
        public override string ToString() { return Display; }
    }

    class Settings
    {
        public string ClientPath = "";   // empty = auto-detect
        public int DelaySeconds = 6;     // wait after the Riot Client window appears before typing
        public string LastUsed = "";
        public bool SkipInstallPrompt;
    }

    static class Store
    {
        static readonly string Dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RiotSwitcher");
        static string AccountsFile { get { return Path.Combine(Dir, "accounts.dat"); } }
        static string SettingsFile { get { return Path.Combine(Dir, "settings.ini"); } }
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("RiotSwitcher/accounts/v1");

        static string B64(string s) { return Convert.ToBase64String(Encoding.UTF8.GetBytes(s ?? "")); }
        static string UnB64(string s) { return Encoding.UTF8.GetString(Convert.FromBase64String(s)); }

        public static List<Account> LoadAccounts()
        {
            var list = new List<Account>();
            if (!File.Exists(AccountsFile)) return list;
            byte[] plain = ProtectedData.Unprotect(File.ReadAllBytes(AccountsFile), Entropy,
                                                   DataProtectionScope.CurrentUser);
            try
            {
                foreach (string line in Encoding.UTF8.GetString(plain).Split('\n'))
                {
                    string[] p = line.Split('\t');
                    if (p.Length != 3) continue;
                    list.Add(new Account { Label = UnB64(p[0]), Username = UnB64(p[1]), Password = UnB64(p[2]) });
                }
            }
            finally { Array.Clear(plain, 0, plain.Length); }
            return list;
        }

        public static void SaveAccounts(List<Account> accounts)
        {
            Directory.CreateDirectory(Dir);
            var sb = new StringBuilder();
            foreach (var a in accounts)
                sb.Append(B64(a.Label)).Append('\t').Append(B64(a.Username)).Append('\t')
                  .Append(B64(a.Password)).Append('\n');
            byte[] plain = Encoding.UTF8.GetBytes(sb.ToString());
            byte[] enc = ProtectedData.Protect(plain, Entropy, DataProtectionScope.CurrentUser);
            Array.Clear(plain, 0, plain.Length);
            string tmp = AccountsFile + ".tmp";
            File.WriteAllBytes(tmp, enc);
            if (File.Exists(AccountsFile)) File.Replace(tmp, AccountsFile, null);
            else File.Move(tmp, AccountsFile);
        }

        public static Settings LoadSettings()
        {
            var s = new Settings();
            try
            {
                if (!File.Exists(SettingsFile)) return s;
                foreach (string line in File.ReadAllLines(SettingsFile))
                {
                    int i = line.IndexOf('=');
                    if (i < 0) continue;
                    string k = line.Substring(0, i).Trim(), v = line.Substring(i + 1).Trim();
                    int n;
                    if (k == "ClientPath") s.ClientPath = v;
                    else if (k == "DelaySeconds" && int.TryParse(v, out n)) s.DelaySeconds = Math.Max(1, Math.Min(60, n));
                    else if (k == "LastUsed") s.LastUsed = v;
                    else if (k == "SkipInstallPrompt") s.SkipInstallPrompt = v == "1";
                }
            }
            catch { }
            return s;
        }

        public static void SaveSettings(Settings s)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                File.WriteAllLines(SettingsFile, new[] {
                    "ClientPath=" + s.ClientPath,
                    "DelaySeconds=" + s.DelaySeconds,
                    "LastUsed=" + s.LastUsed,
                    "SkipInstallPrompt=" + (s.SkipInstallPrompt ? "1" : "0") });
            }
            catch { }
        }
    }

    static class Startup
    {
        const string Key = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string Name = "RiotAccountSwitcher";

        public static bool IsEnabled()
        {
            using (var k = Registry.CurrentUser.OpenSubKey(Key))
                return k != null && k.GetValue(Name) != null;
        }

        public static void Set(bool on) { Set(on, Application.ExecutablePath); }

        public static void Set(bool on, string exePath)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(Key))
            {
                if (on) k.SetValue(Name, "\"" + exePath + "\"");
                else k.DeleteValue(Name, false);
            }
        }
    }

    // ------------------------------------------------------------------ win32

    static class Native
    {
        public const int INPUT_KEYBOARD = 1;
        public const uint KEYEVENTF_KEYUP = 0x0002, KEYEVENTF_UNICODE = 0x0004;
        public const ushort VK_TAB = 0x09, VK_RETURN = 0x0D, VK_CONTROL = 0x11, VK_MENU = 0x12, VK_A = 0x41;

        [StructLayout(LayoutKind.Sequential)]
        public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Explicit)]
        public struct InputUnion { [FieldOffset(0)] public MOUSEINPUT mi; [FieldOffset(0)] public KEYBDINPUT ki; }
        [StructLayout(LayoutKind.Sequential)]
        public struct INPUT { public uint type; public InputUnion u; }
        [StructLayout(LayoutKind.Sequential)]
        public struct RECT { public int Left, Top, Right, Bottom; }

        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr hWnd, int cmd);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr hWnd, out RECT r);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);
        [DllImport("user32.dll", SetLastError = true)] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
    }

    // ------------------------------------------------------------------ riot client automation

    static class RiotClient
    {
        static readonly string[] GameProcesses = {
            "LeagueClient", "LeagueClientUx", "LeagueClientUxRender", "League of Legends",
            "VALORANT", "VALORANT-Win64-Shipping", "LoR", "Legends of Runeterra" };

        static bool IsClientProcess(string name)
        {
            return name.StartsWith("RiotClient", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Riot Client", StringComparison.OrdinalIgnoreCase);
        }

        public static string FindClient(string overridePath)
        {
            if (!string.IsNullOrEmpty(overridePath) && File.Exists(overridePath)) return overridePath;
            try
            {
                string json = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                                           "Riot Games", "RiotClientInstalls.json");
                if (File.Exists(json))
                {
                    string text = File.ReadAllText(json);
                    foreach (string key in new[] { "rc_default", "rc_live", "rc_beta" })
                    {
                        Match m = Regex.Match(text, "\"" + key + "\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"");
                        if (!m.Success) continue;
                        string p = m.Groups[1].Value.Replace("\\\\", "\\").Replace('/', '\\');
                        if (File.Exists(p)) return p;
                    }
                }
            }
            catch { }
            foreach (DriveInfo d in DriveInfo.GetDrives())
            {
                try
                {
                    if (d.DriveType != DriveType.Fixed) continue;
                    string p = Path.Combine(d.Name, "Riot Games", "Riot Client", "RiotClientServices.exe");
                    if (File.Exists(p)) return p;
                }
                catch { }
            }
            return null;
        }

        public static bool GameRunning()
        {
            foreach (string g in GameProcesses)
            {
                Process[] ps = Process.GetProcessesByName(g);
                bool any = ps.Length > 0;
                foreach (var p in ps) p.Dispose();
                if (any) return true;
            }
            return false;
        }

        static void CloseEverything()
        {
            var victims = new List<Process>();
            foreach (var p in Process.GetProcesses())
            {
                string n;
                try { n = p.ProcessName; } catch { p.Dispose(); continue; }
                if (IsClientProcess(n) || GameProcesses.Contains(n, StringComparer.OrdinalIgnoreCase)) victims.Add(p);
                else p.Dispose();
            }
            foreach (var p in victims) { try { p.Kill(); } catch { } }
            foreach (var p in victims) { try { p.WaitForExit(8000); } catch { } p.Dispose(); }
            if (victims.Count > 0) Thread.Sleep(1000);
        }

        // Removes the saved "stay signed in" session so the client opens on the login screen.
        static bool ClearSession()
        {
            string f = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                                    "Riot Games", "Riot Client", "Data", "RiotGamesPrivateSettings.yaml");
            for (int i = 0; i < 10; i++)
            {
                try { if (File.Exists(f)) File.Delete(f); return true; }
                catch (IOException) { Thread.Sleep(500); }
                catch (UnauthorizedAccessException) { Thread.Sleep(500); }
            }
            return false;
        }

        static HashSet<uint> ClientPids()
        {
            var pids = new HashSet<uint>();
            foreach (var p in Process.GetProcesses())
            {
                try { if (IsClientProcess(p.ProcessName)) pids.Add((uint)p.Id); } catch { }
                finally { p.Dispose(); }
            }
            return pids;
        }

        // Largest visible window that belongs to a Riot Client process.
        static IntPtr FindMainWindow()
        {
            HashSet<uint> pids = ClientPids();
            IntPtr best = IntPtr.Zero;
            long bestArea = 0;
            Native.EnumWindows((h, l) =>
            {
                if (!Native.IsWindowVisible(h)) return true;
                uint pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (!pids.Contains(pid)) return true;
                Native.RECT r;
                Native.GetWindowRect(h, out r);
                long w = r.Right - r.Left, ht = r.Bottom - r.Top;
                if (w < 400 || ht < 300) return true;
                if (w * ht > bestArea) { bestArea = w * ht; best = h; }
                return true;
            }, IntPtr.Zero);
            return best;
        }

        static bool RiotIsForeground()
        {
            IntPtr h = Native.GetForegroundWindow();
            if (h == IntPtr.Zero) return false;
            uint pid;
            Native.GetWindowThreadProcessId(h, out pid);
            try { using (var p = Process.GetProcessById((int)pid)) return IsClientProcess(p.ProcessName); }
            catch { return false; }
        }

        static bool BringToFront(IntPtr h)
        {
            if (Native.IsIconic(h)) Native.ShowWindow(h, 9 /* SW_RESTORE */);
            for (int i = 0; i < 6; i++)
            {
                // Tapping Alt lets a background app hand focus to another window.
                Native.keybd_event((byte)Native.VK_MENU, 0, 0, UIntPtr.Zero);
                Native.keybd_event((byte)Native.VK_MENU, 0, Native.KEYEVENTF_KEYUP, UIntPtr.Zero);
                Native.SetForegroundWindow(h);
                Thread.Sleep(250);
                if (RiotIsForeground()) return true;
            }
            return false;
        }

        static void Send(params Native.INPUT[] inputs)
        {
            Native.SendInput((uint)inputs.Length, inputs, Marshal.SizeOf(typeof(Native.INPUT)));
        }

        static Native.INPUT Vk(ushort vk, bool up)
        {
            var i = new Native.INPUT { type = Native.INPUT_KEYBOARD };
            i.u.ki.wVk = vk;
            i.u.ki.dwFlags = up ? Native.KEYEVENTF_KEYUP : 0;
            return i;
        }

        static Native.INPUT Uni(char c, bool up)
        {
            var i = new Native.INPUT { type = Native.INPUT_KEYBOARD };
            i.u.ki.wScan = c;
            i.u.ki.dwFlags = Native.KEYEVENTF_UNICODE | (up ? Native.KEYEVENTF_KEYUP : 0);
            return i;
        }

        static void Press(ushort vk) { Send(Vk(vk, false), Vk(vk, true)); Thread.Sleep(60); }

        // Types text into the focused field, re-checking before every key that the Riot Client
        // still has focus, so a password can never end up in another window.
        static bool TypeField(string text)
        {
            if (!RiotIsForeground()) return false;
            Send(Vk(Native.VK_CONTROL, false), Vk(Native.VK_A, false), Vk(Native.VK_A, true), Vk(Native.VK_CONTROL, true));
            Thread.Sleep(60);
            foreach (char c in text)
            {
                if (!RiotIsForeground()) return false;
                Send(Uni(c, false), Uni(c, true));
                Thread.Sleep(8);
            }
            return true;
        }

        const string FocusLost = "The Riot Client lost focus while typing, so I stopped. Try again and leave the keyboard alone for a few seconds.";

        // Returns null on success, or a message describing what went wrong.
        public static string SignIn(string clientPathOverride, string user, string password, int delaySeconds)
        {
            string exe = FindClient(clientPathOverride);
            if (exe == null) return "Couldn't find the Riot Client. Set its location in Manage accounts.";

            CloseEverything();
            if (!ClearSession()) return "Couldn't sign the previous account out (its session file is locked). Try again.";

            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(exe) });

            var sw = Stopwatch.StartNew();
            IntPtr h = IntPtr.Zero;
            while (sw.Elapsed.TotalSeconds < 90 && (h = FindMainWindow()) == IntPtr.Zero) Thread.Sleep(500);
            if (h == IntPtr.Zero) return "The Riot Client window didn't show up within 90 seconds.";

            Thread.Sleep(delaySeconds * 1000);   // let the login form finish loading
            h = FindMainWindow();
            if (h == IntPtr.Zero) return "The Riot Client window closed before I could sign in.";
            if (!BringToFront(h)) return "Couldn't bring the Riot Client to the front. Click it once, then try again.";
            Thread.Sleep(300);

            if (!TypeField(user)) return FocusLost;
            Press(Native.VK_TAB);
            if (!TypeField(password)) return FocusLost;
            if (!RiotIsForeground()) return FocusLost;
            Press(Native.VK_RETURN);
            return null;
        }
    }

    // ------------------------------------------------------------------ icon

    static class Icons
    {
        static Icon app;
        public static Icon App
        {
            get
            {
                if (app == null)
                    using (var bmp = Draw(Math.Max(16, SystemInformation.SmallIconSize.Width)))
                        app = Icon.FromHandle(bmp.GetHicon());
                return app;
            }
        }

        public static Bitmap Draw(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            float k = size / 64f;
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (var b = new SolidBrush(Color.FromArgb(230, 57, 70))) g.FillEllipse(b, 1 * k, 1 * k, 62 * k, 62 * k);
                using (var pen = new Pen(Color.White, 5.5f * k))
                using (var cap = new AdjustableArrowCap(2.2f, 2.2f, true))
                {
                    pen.StartCap = LineCap.Round;
                    pen.CustomEndCap = cap;
                    g.DrawLine(pen, 15 * k, 24 * k, 42 * k, 24 * k);
                    g.DrawLine(pen, 49 * k, 40 * k, 22 * k, 40 * k);
                }
            }
            return bmp;
        }

        // Writes a multi-size .ico (PNG frames) for the .exe's file icon.
        public static void WriteIco(string path)
        {
            int[] sizes = { 16, 24, 32, 48, 64, 256 };
            var pngs = new List<byte[]>();
            foreach (int s in sizes)
                using (var bmp = Draw(s))
                using (var ms = new MemoryStream()) { bmp.Save(ms, ImageFormat.Png); pngs.Add(ms.ToArray()); }
            using (var w = new BinaryWriter(File.Create(path)))
            {
                w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
                int offset = 6 + 16 * sizes.Length;
                for (int i = 0; i < sizes.Length; i++)
                {
                    byte dim = (byte)(sizes[i] >= 256 ? 0 : sizes[i]);
                    w.Write(dim); w.Write(dim); w.Write((byte)0); w.Write((byte)0);
                    w.Write((short)1); w.Write((short)32); w.Write(pngs[i].Length); w.Write(offset);
                    offset += pngs[i].Length;
                }
                foreach (var p in pngs) w.Write(p);
            }
        }
    }

    // ------------------------------------------------------------------ theme
    // Note: keep this file ASCII-only. Special characters are written as \u escapes.

    static class Ui
    {
        static float scale = 1f;
        public static void Init() { using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f; }
        public static int S(int px) { return (int)Math.Round(px * scale); }
        public static float Sf(float px) { return px * scale; }

        public static Label AddLabel(Control parent, string text, Font font, Color color, Point at, int maxWidth = 0)
        {
            var l = new PassLabel
            {
                Text = text, Font = font, ForeColor = color, BackColor = parent.BackColor,
                AutoSize = true, UseMnemonic = false, Location = at
            };
            if (maxWidth > 0) l.MaximumSize = new Size(maxWidth, 0);
            parent.Controls.Add(l);
            return l;
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern IntPtr SendMessage(IntPtr h, int msg, IntPtr w, string l);

        public static void Cue(TextBox box, string text)
        {
            EventHandler set = (s, e) => SendMessage(box.Handle, 0x1501 /* EM_SETCUEBANNER */, (IntPtr)1, text);
            if (box.IsHandleCreated) set(null, null); else box.HandleCreated += set;
        }
    }

    // Label that lets mouse clicks fall through, so the window can be dragged by its text.
    class PassLabel : Label
    {
        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x84 /* WM_NCHITTEST */) m.Result = (IntPtr)(-1) /* HTTRANSPARENT */;
        }
    }

    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(15, 17, 21);
        public static readonly Color Surface = Color.FromArgb(24, 27, 33);
        public static readonly Color SurfaceHover = Color.FromArgb(33, 37, 45);
        public static readonly Color Selected = Color.FromArgb(42, 25, 30);
        public static readonly Color Border = Color.FromArgb(44, 49, 58);
        public static readonly Color Field = Color.FromArgb(30, 34, 41);
        public static readonly Color FieldBorder = Color.FromArgb(52, 58, 68);
        public static readonly Color Text = Color.FromArgb(236, 238, 242);
        public static readonly Color Muted = Color.FromArgb(139, 147, 161);
        public static readonly Color Accent = Color.FromArgb(230, 57, 70);
        public static readonly Color AccentHover = Color.FromArgb(244, 86, 98);
        public static readonly Color AccentDown = Color.FromArgb(198, 40, 54);
        public static readonly Color Good = Color.FromArgb(52, 211, 130);
        public static readonly Color GoodBg = Color.FromArgb(24, 52, 40);

        static readonly Color[] AvatarColors = {
            Color.FromArgb(230, 57, 70), Color.FromArgb(58, 134, 255), Color.FromArgb(131, 56, 236),
            Color.FromArgb(6, 182, 140), Color.FromArgb(245, 158, 11), Color.FromArgb(236, 72, 153) };

        public static Font Body, BodyBold, Small, Title, Caps, Initial;

        public static void Init()
        {
            Body = new Font("Segoe UI", 9.75f);
            BodyBold = new Font("Segoe UI Semibold", 9.75f);
            Small = new Font("Segoe UI", 8.75f);
            Title = new Font("Segoe UI Semibold", 15f);
            Caps = new Font("Segoe UI Semibold", 8f);
            Initial = new Font("Segoe UI Semibold", 12f);
        }

        public static Color AvatarColor(string s)
        {
            int h = 0;
            foreach (char c in (s ?? "").ToLowerInvariant()) h = unchecked(h * 31 + c);
            return AvatarColors[(h & 0x7fffffff) % AvatarColors.Length];
        }

        public static string InitialOf(string s)
        {
            s = (s ?? "").Trim();
            return s.Length == 0 ? "?" : s.Substring(0, 1).ToUpperInvariant();
        }

        public static GraphicsPath Round(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRound(Graphics g, RectangleF r, float radius, Color fill, Color border)
        {
            using (var path = Round(r, radius))
            {
                using (var b = new SolidBrush(fill)) g.FillPath(b, path);
                if (border != Color.Empty) using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
        }

        public static void DrawAvatar(Graphics g, string name, RectangleF r)
        {
            using (var b = new SolidBrush(AvatarColor(name))) g.FillEllipse(b, r);
            using (var f = new Font("Segoe UI Semibold", r.Height * 0.40f, GraphicsUnit.Pixel))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                g.DrawString(InitialOf(name), f, Brushes.White, new RectangleF(r.X, r.Y + r.Height * 0.03f, r.Width, r.Height), sf);
        }

        public static Bitmap Avatar(string name, int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                DrawAvatar(g, name, new RectangleF(0, 0, size - 1, size - 1));
            }
            return bmp;
        }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)] public static extern int SetWindowTheme(IntPtr h, string app, string idList);

        static int ColorRef(Color c) { return c.R | (c.G << 8) | (c.B << 16); }

        [StructLayout(LayoutKind.Sequential)]
        struct MARGINS { public int Left, Right, Top, Bottom; }
        [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr h, ref MARGINS m);

        // Gives a borderless window a soft drop shadow, rounded corners (Windows 11) and a
        // subtle border, so it looks like a modern app instead of a bare rectangle.
        public static void ModernFrame(IntPtr h)
        {
            try
            {
                int on = 1; DwmSetWindowAttribute(h, 20, ref on, 4);           // dark mode
                int policy = 2; DwmSetWindowAttribute(h, 2, ref policy, 4);    // let DWM draw the shadow
                var m = new MARGINS { Left = 1, Right = 1, Top = 1, Bottom = 1 };
                DwmExtendFrameIntoClientArea(h, ref m);
                RoundCorners(h);
                int border = ColorRef(Border); DwmSetWindowAttribute(h, 34, ref border, 4);
            }
            catch { }
        }

        public static void RoundCorners(IntPtr h)
        {
            try { int round = 2; DwmSetWindowAttribute(h, 33, ref round, 4); } catch { }
        }
    }

    // ------------------------------------------------------------------ controls

    // Borderless window with its own minimize/close buttons. Drag it by any empty area.
    class ThemedForm : Form
    {
        readonly bool minimizable;

        public ThemedForm(string title, bool minimizable)
        {
            this.minimizable = minimizable;
            Text = title;
            Icon = Icons.App;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            Font = Theme.Body;
            FormBorderStyle = FormBorderStyle.None;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            DoubleBuffered = true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.Style |= 0x00020000;   // WS_MINIMIZEBOX: lets a taskbar click minimize/restore
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.ModernFrame(Handle);
        }

        protected override void OnLoad(EventArgs e)
        {
            base.OnLoad(e);
            int x = ClientSize.Width - Ui.S(12), y = Ui.S(12);
            var close = new CaptionButton(true);
            x -= close.Width;
            close.Location = new Point(x, y);
            Controls.Add(close);
            close.BringToFront();
            if (minimizable)
            {
                var min = new CaptionButton(false);
                x -= min.Width + Ui.S(4);
                min.Location = new Point(x, y);
                Controls.Add(min);
                min.BringToFront();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_NCHITTEST = 0x84, WM_NCLBUTTONDBLCLK = 0xA3, HTCLIENT = 1, HTCAPTION = 2;
            if (m.Msg == WM_NCLBUTTONDBLCLK) return;   // no maximize on double-click
            base.WndProc(ref m);
            if (m.Msg == WM_NCHITTEST && (int)m.Result == HTCLIENT) m.Result = (IntPtr)HTCAPTION;
        }
    }

    // Rounded minimize / close button for the custom window frame.
    class CaptionButton : Control
    {
        readonly bool isClose;
        bool hover;

        public CaptionButton(bool isClose)
        {
            this.isClose = isClose;
            Size = new Size(Ui.S(32), Ui.S(32));
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnClick(EventArgs e)
        {
            base.OnClick(e);
            Form f = FindForm();
            if (f == null) return;
            if (isClose) f.Close(); else f.WindowState = FormWindowState.Minimized;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (hover)
                Theme.FillRound(g, new RectangleF(0, 0, Width - 1, Height - 1), Ui.Sf(8),
                                isClose ? Theme.Accent : Theme.SurfaceHover, Color.Empty);
            float c = Width / 2f, h = Ui.Sf(5);
            using (var pen = new Pen(hover ? (isClose ? Color.White : Theme.Text) : Theme.Muted, Ui.Sf(1.5f)))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (isClose)
                {
                    g.DrawLine(pen, c - h, c - h, c + h, c + h);
                    g.DrawLine(pen, c + h, c - h, c - h, c + h);
                }
                else g.DrawLine(pen, c - h, c, c + h, c);
            }
        }
    }

    class FlatButton : Button
    {
        public bool Primary;
        bool hover, down;

        public FlatButton(string text, bool primary)
        {
            Text = text;
            Primary = primary;
            Font = Theme.BodyBold;
            Cursor = Cursors.Hand;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Fit(0);
        }

        public FlatButton Fit(int minWidth)
        {
            int w = TextRenderer.MeasureText(Text, Font).Width + Ui.S(34);
            Size = new Size(Math.Max(w, minWidth), Ui.S(36));
            return this;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; down = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { down = true; Invalidate(); base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { down = false; Invalidate(); base.OnMouseUp(e); }
        protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }
        protected override bool ShowFocusCues { get { return false; } }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fill, border = Color.Empty, text;
            if (!Enabled) { fill = Theme.Surface; border = Theme.Border; text = Color.FromArgb(90, 97, 110); }
            else if (Primary) { fill = down ? Theme.AccentDown : hover ? Theme.AccentHover : Theme.Accent; text = Color.White; }
            else { fill = down ? Theme.Surface : hover ? Theme.SurfaceHover : Theme.Field; border = Theme.FieldBorder; text = Theme.Text; }
            Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.Sf(8), fill, border);
            TextRenderer.DrawText(g, Text, Font, ClientRectangle, text, fill,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
        }
    }

    // Rounded panel used to group settings; draws divider lines at the given y positions.
    class Card : Panel
    {
        public readonly List<int> Dividers = new List<int>();

        public Card()
        {
            BackColor = Theme.Surface;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void WndProc(ref Message m)
        {
            base.WndProc(ref m);
            if (m.Msg == 0x84 /* WM_NCHITTEST */) m.Result = (IntPtr)(-1) /* HTTRANSPARENT: drag the window */;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.Sf(12), Theme.Surface, Theme.Border);
            using (var pen = new Pen(Theme.Border))
                foreach (int y in Dividers) g.DrawLine(pen, Ui.S(18), y, Width - Ui.S(18), y);
        }
    }

    // Text box with a rounded dark frame and an optional clickable word on the right ("Show").
    class InputBox : Panel
    {
        public readonly TextBox Box;
        Label side;

        public InputBox(int width)
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.Field;
            Size = new Size(width, Ui.S(36));
            Cursor = Cursors.IBeam;
            Box = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, Font = Theme.Body };
            Box.GotFocus += (s, e) => Invalidate();
            Box.LostFocus += (s, e) => Invalidate();
            Controls.Add(Box);
            Click += (s, e) => Box.Focus();
        }

        public void SetSide(string text, EventHandler click)
        {
            side = new Label { AutoSize = true, Text = text, Font = Theme.Small, ForeColor = Theme.Muted, BackColor = Theme.Field, Cursor = Cursors.Hand };
            side.Click += click;
            side.MouseEnter += (s, e) => side.ForeColor = Theme.Text;
            side.MouseLeave += (s, e) => side.ForeColor = Theme.Muted;
            Controls.Add(side);
            PerformLayout();
        }

        public string SideText { set { side.Text = value; PerformLayout(); } }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (Box == null) return;
            int pad = Ui.S(12), right = Width - pad;
            if (side != null)
            {
                side.Location = new Point(right - side.Width, (Height - side.Height) / 2);
                right = side.Left - Ui.S(8);
            }
            Box.Location = new Point(pad, (Height - Box.Height) / 2);
            Box.Width = Math.Max(10, right - pad);
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            Theme.FillRound(g, new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f), Ui.Sf(8), Theme.Field,
                            Box.Focused ? Theme.Accent : Theme.FieldBorder);
        }
    }

    // On/off switch.
    class Toggle : CheckBox
    {
        public Toggle()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                     ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            AutoSize = false;
            Size = new Size(Ui.S(44), Ui.S(24));
            Cursor = Cursors.Hand;
            Text = "";
        }

        protected override void OnCheckedChanged(EventArgs e) { Invalidate(); base.OnCheckedChanged(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent != null ? Parent.BackColor : Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var track = new RectangleF(0.5f, 0.5f, Width - 1.5f, Height - 1.5f);
            Theme.FillRound(g, track, track.Height / 2, Checked ? Theme.Accent : Theme.FieldBorder, Color.Empty);
            float pad = Ui.Sf(3), d = track.Height - 2 * pad;
            float x = Checked ? track.Right - pad - d : track.X + pad;
            g.FillEllipse(Brushes.White, x, track.Y + pad, d, d);
        }
    }

    // [ - ]  6 s  [ + ]
    class Stepper : Panel
    {
        readonly Label value;
        readonly int min, max;
        int current;

        public Stepper(int min, int max, int start)
        {
            this.min = min; this.max = max;
            BackColor = Theme.Surface;
            int b = Ui.S(34), mid = Ui.S(58);
            Size = new Size(2 * b + mid, b);
            var minus = new FlatButton("−", false) { Size = new Size(b, b), Location = new Point(0, 0), Font = Theme.Body };
            var plus = new FlatButton("+", false) { Size = new Size(b, b), Location = new Point(b + mid, 0), Font = Theme.Body };
            value = new Label { AutoSize = false, Size = new Size(mid, b), Location = new Point(b, 0), TextAlign = ContentAlignment.MiddleCenter,
                                Font = Theme.BodyBold, ForeColor = Theme.Text, BackColor = Theme.Surface };
            minus.Click += (s, e) => Value = current - 1;
            plus.Click += (s, e) => Value = current + 1;
            Controls.Add(minus); Controls.Add(value); Controls.Add(plus);
            Value = start;
        }

        public int Value
        {
            get { return current; }
            set { current = Math.Max(min, Math.Min(max, value)); this.value.Text = current + " s"; }
        }
    }

    // Owner-drawn list that shows each account as a card with an avatar.
    class AccountList : ListBox
    {
        readonly Settings settings;
        int hover = -1;

        public AccountList(Settings settings)
        {
            this.settings = settings;
            DrawMode = DrawMode.OwnerDrawFixed;
            ItemHeight = Ui.S(64);
            BorderStyle = BorderStyle.None;
            IntegralHeight = false;
            BackColor = Theme.Bg;
            ForeColor = Theme.Text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Theme.SetWindowTheme(Handle, "DarkMode_Explorer", null);   // dark scrollbar
        }

        protected override void OnSelectedIndexChanged(EventArgs e) { Invalidate(); base.OnSelectedIndexChanged(e); }
        protected override void OnMouseLeave(EventArgs e) { hover = -1; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            int i = IndexFromPoint(e.Location);
            if (i != hover) { hover = i; Invalidate(); }
            base.OnMouseMove(e);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Theme.Bg);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

            if (Items.Count == 0)
            {
                var r = new RectangleF(0.5f, Ui.Sf(3), Width - 1.5f, Height - Ui.Sf(4));
                using (var path = Theme.Round(r, Ui.Sf(12)))
                using (var pen = new Pen(Theme.FieldBorder) { DashStyle = DashStyle.Dash })
                    g.DrawPath(pen, path);
                TextRenderer.DrawText(g, "No accounts yet\nClick “Add account” to add your first one.", Theme.Body,
                    Rectangle.Round(r), Theme.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
                return;
            }

            for (int i = TopIndex; i < Items.Count; i++)
            {
                Rectangle r = GetItemRectangle(i);
                if (r.Top > ClientSize.Height) break;
                DrawCard(g, (Account)Items[i], r, i == SelectedIndex, i == hover);
            }
        }

        void DrawCard(Graphics g, Account a, Rectangle r, bool selected, bool hot)
        {
            var card = new RectangleF(r.X + 0.5f, r.Y + Ui.Sf(3) + 0.5f, r.Width - 1.5f, r.Height - Ui.Sf(6) - 1f);
            Color fill = selected ? Theme.Selected : hot ? Theme.SurfaceHover : Theme.Surface;
            Theme.FillRound(g, card, Ui.Sf(10), fill, selected ? Theme.Accent : Theme.Border);

            float av = Ui.Sf(38);
            var avatar = new RectangleF(card.X + Ui.Sf(14), card.Y + (card.Height - av) / 2, av, av);
            Theme.DrawAvatar(g, a.Display, avatar);

            int tx = (int)(avatar.Right + Ui.Sf(14));
            TextRenderer.DrawText(g, a.Display, Theme.BodyBold, new Point(tx, (int)(card.Y + Ui.Sf(10))), Theme.Text, fill, TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, a.Username, Theme.Small, new Point(tx, (int)(card.Y + Ui.Sf(31))), Theme.Muted, fill, TextFormatFlags.NoPrefix);

            if (!string.IsNullOrEmpty(settings.LastUsed) && a.Display == settings.LastUsed)
            {
                const string badge = "Last used";
                Size ts = TextRenderer.MeasureText(badge, Theme.Small);
                float h = Ui.Sf(24), w = ts.Width + Ui.Sf(26);
                var pill = new RectangleF(card.Right - Ui.Sf(14) - w, card.Y + (card.Height - h) / 2, w, h);
                Theme.FillRound(g, pill, h / 2, Theme.GoodBg, Color.Empty);
                float dot = Ui.Sf(6);
                using (var b = new SolidBrush(Theme.Good)) g.FillEllipse(b, pill.X + Ui.Sf(10), pill.Y + (h - dot) / 2, dot, dot);
                TextRenderer.DrawText(g, badge, Theme.Small, new Point((int)(pill.X + Ui.Sf(19)), (int)(pill.Y + (h - ts.Height) / 2)),
                                      Theme.Good, Theme.GoodBg, TextFormatFlags.NoPrefix);
            }
        }
    }

    // Dark tray menu.
    class MenuRenderer : ToolStripProfessionalRenderer
    {
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e) { e.Graphics.Clear(Theme.Surface); }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using (var pen = new Pen(Theme.Border))
                e.Graphics.DrawRectangle(pen, 0, 0, e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e) { }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(Ui.Sf(5), 1, e.Item.Width - Ui.Sf(10), e.Item.Height - 2);
            Theme.FillRound(e.Graphics, r, Ui.Sf(6), Theme.SurfaceHover, Color.Empty);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            Color c = !e.Item.Enabled ? Theme.Muted : (e.Text != e.Item.Text ? Theme.Good : Theme.Text);
            TextRenderer.DrawText(e.Graphics, e.Text, e.TextFont, e.TextRectangle, c, e.TextFormat | TextFormatFlags.NoPrefix);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using (var pen = new Pen(Theme.Border)) e.Graphics.DrawLine(pen, Ui.S(12), y, e.Item.Width - Ui.S(12), y);
        }
    }

    // ------------------------------------------------------------------ add / edit account

    class AccountDialog : ThemedForm
    {
        readonly InputBox nick, user, pass;
        readonly Label error;
        readonly PictureBox avatar;
        readonly int pad = Ui.S(24), width = Ui.S(360);
        public Account Result;

        public AccountDialog(Account existing) : base(existing == null ? "Add account" : "Edit account", false)
        {
            ShowInTaskbar = false;
            MinimizeBox = false;
            int x = pad, y = pad;

            avatar = new PictureBox { Size = new Size(Ui.S(44), Ui.S(44)), Location = new Point(x, y), BackColor = Theme.Bg };
            Controls.Add(avatar);
            Ui.AddLabel(this, existing == null ? "Add account" : "Edit account", Theme.Title, Theme.Text, new Point(x + Ui.S(56), y - Ui.S(3)));
            Ui.AddLabel(this, "Saved encrypted. Only you can read it, on this PC.", Theme.Small, Theme.Muted, new Point(x + Ui.S(58), y + Ui.S(26)));
            y += Ui.S(44) + Ui.S(24);

            nick = Field("NICKNAME", "Shown in the tray menu, e.g. Main", ref y);
            user = Field("RIOT USERNAME", "", ref y);
            pass = Field("PASSWORD", "", ref y);
            pass.Box.UseSystemPasswordChar = true;
            pass.SetSide("Show", (s, e) =>
            {
                pass.Box.UseSystemPasswordChar = !pass.Box.UseSystemPasswordChar;
                pass.SideText = pass.Box.UseSystemPasswordChar ? "Show" : "Hide";
            });

            error = Ui.AddLabel(this, "", Theme.Small, Theme.AccentHover, new Point(x, y - Ui.S(4)));
            y += Ui.S(18);

            var save = new FlatButton("Save", true).Fit(Ui.S(96));
            var cancel = new FlatButton("Cancel", false).Fit(Ui.S(96));
            save.Location = new Point(x + width - save.Width, y);
            cancel.Location = new Point(save.Left - Ui.S(8) - cancel.Width, y);
            cancel.DialogResult = DialogResult.Cancel;
            save.Click += (s, e) => Accept();
            Controls.Add(save); Controls.Add(cancel);
            AcceptButton = save; CancelButton = cancel;
            y += save.Height + pad;

            ClientSize = new Size(width + 2 * pad, y);

            if (existing != null)
            {
                nick.Box.Text = existing.Label; user.Box.Text = existing.Username; pass.Box.Text = existing.Password;
            }
            nick.Box.TextChanged += (s, e) => UpdateAvatar();
            user.Box.TextChanged += (s, e) => UpdateAvatar();
            UpdateAvatar();
        }

        InputBox Field(string caption, string cue, ref int y)
        {
            Ui.AddLabel(this, caption, Theme.Caps, Theme.Muted, new Point(pad, y));
            y += Ui.S(20);
            var box = new InputBox(width) { Location = new Point(pad, y) };
            if (cue.Length > 0) Ui.Cue(box.Box, cue);
            Controls.Add(box);
            y += box.Height + Ui.S(16);
            return box;
        }

        void UpdateAvatar()
        {
            string name = nick.Box.Text.Trim().Length > 0 ? nick.Box.Text : user.Box.Text;
            var old = avatar.Image;
            avatar.Image = Theme.Avatar(name, avatar.Width);
            if (old != null) old.Dispose();
        }

        void Accept()
        {
            if (user.Box.Text.Trim().Length == 0) { error.Text = "Enter the Riot username."; user.Box.Focus(); return; }
            if (pass.Box.Text.Length == 0) { error.Text = "Enter the password."; pass.Box.Focus(); return; }
            Result = new Account { Label = nick.Box.Text.Trim(), Username = user.Box.Text.Trim(), Password = pass.Box.Text };
            DialogResult = DialogResult.OK;
        }
    }

    // ------------------------------------------------------------------ manage window

    class ManageForm : ThemedForm
    {
        readonly List<Account> accounts;
        readonly Settings settings;
        readonly AccountList list;
        readonly Stepper delay;
        readonly InputBox path;
        readonly Label detected;
        readonly Toggle startup;
        readonly FlatButton editBtn, removeBtn, upBtn, downBtn;

        public ManageForm(List<Account> accounts, Settings settings) : base("Riot Account Switcher", true)
        {
            this.accounts = accounts; this.settings = settings;
            int pad = Ui.S(24), W = Ui.S(500), x = pad, y = pad;

            // header
            Controls.Add(new PictureBox { Image = Icons.Draw(Ui.S(44)), Size = new Size(Ui.S(44), Ui.S(44)), Location = new Point(x, y), BackColor = Theme.Bg });
            Ui.AddLabel(this, "Riot Account Switcher", Theme.Title, Theme.Text, new Point(x + Ui.S(56), y - Ui.S(3)));
            Ui.AddLabel(this, "Click the tray icon by the clock to switch accounts.", Theme.Small, Theme.Muted, new Point(x + Ui.S(58), y + Ui.S(26)));
            y += Ui.S(44) + Ui.S(28);

            // accounts
            var add = new FlatButton("+  Add account", true);
            add.Location = new Point(x + W - add.Width, y);
            add.Click += (s, e) => AddAccount();
            Controls.Add(add);
            Ui.AddLabel(this, "ACCOUNTS", Theme.Caps, Theme.Muted, new Point(x, y + Ui.S(11)));
            y += add.Height + Ui.S(10);

            list = new AccountList(settings) { Location = new Point(x, y), Size = new Size(W, Ui.S(64) * 3 + Ui.S(2)) };
            list.DoubleClick += (s, e) => EditSelected();
            list.KeyDown += (s, e) => { if (e.KeyCode == Keys.Delete) RemoveSelected(); };
            list.SelectedIndexChanged += (s, e) => UpdateButtons();
            Controls.Add(list);
            y += list.Height + Ui.S(10);

            editBtn = new FlatButton("Edit", false).Fit(Ui.S(80));
            removeBtn = new FlatButton("Remove", false).Fit(Ui.S(80));
            upBtn = new FlatButton("↑  Move up", false);
            downBtn = new FlatButton("↓  Move down", false);
            editBtn.Click += (s, e) => EditSelected();
            removeBtn.Click += (s, e) => RemoveSelected();
            upBtn.Click += (s, e) => MoveSelected(-1);
            downBtn.Click += (s, e) => MoveSelected(1);
            int bx = x;
            foreach (var b in new[] { editBtn, removeBtn, upBtn, downBtn })
            {
                b.Location = new Point(bx, y);
                bx += b.Width + Ui.S(8);
                Controls.Add(b);
            }
            y += Ui.S(36) + Ui.S(30);

            // settings card
            Ui.AddLabel(this, "SETTINGS", Theme.Caps, Theme.Muted, new Point(x, y));
            y += Ui.S(24);
            var card = new Card { Location = new Point(x, y), Width = W };
            int cx = Ui.S(18), cw = W - 2 * cx, cy = Ui.S(16);

            delay = new Stepper(1, 60, settings.DelaySeconds);
            delay.Location = new Point(cx + cw - delay.Width, cy + Ui.S(4));
            card.Controls.Add(delay);
            Ui.AddLabel(card, "Wait before typing", Theme.BodyBold, Theme.Text, new Point(cx, cy));
            Ui.AddLabel(card, "Raise this if it types before the login screen has loaded.", Theme.Small, Theme.Muted,
                        new Point(cx, cy + Ui.S(22)), cw - delay.Width - Ui.S(16));
            cy += Ui.S(58);
            card.Dividers.Add(cy);
            cy += Ui.S(16);

            Ui.AddLabel(card, "Riot Client location", Theme.BodyBold, Theme.Text, new Point(cx, cy));
            detected = Ui.AddLabel(card, "", Theme.Small, Theme.Muted, new Point(cx, cy + Ui.S(22)));
            detected.AutoSize = false;
            detected.AutoEllipsis = true;
            detected.Size = new Size(cw, Ui.S(18));
            cy += Ui.S(48);
            var browse = new FlatButton("Browse…", false);
            browse.Location = new Point(cx + cw - browse.Width, cy);
            browse.Click += (s, e) => Browse();
            path = new InputBox(cw - browse.Width - Ui.S(8)) { Location = new Point(cx, cy) };
            path.Box.Text = settings.ClientPath;
            Ui.Cue(path.Box, "Auto-detect");
            path.Box.TextChanged += (s, e) => UpdateDetected();
            card.Controls.Add(path);
            card.Controls.Add(browse);
            cy += Ui.S(36) + Ui.S(16);
            card.Dividers.Add(cy);
            cy += Ui.S(16);

            startup = new Toggle();
            startup.Location = new Point(cx + cw - startup.Width, cy + Ui.S(9));
            try { startup.Checked = Startup.IsEnabled(); } catch { }
            card.Controls.Add(startup);
            Ui.AddLabel(card, "Start with Windows", Theme.BodyBold, Theme.Text, new Point(cx, cy));
            Ui.AddLabel(card, "Keep the switcher in your tray after a restart.", Theme.Small, Theme.Muted, new Point(cx, cy + Ui.S(22)));
            cy += Ui.S(42) + Ui.S(16);

            card.Height = cy;
            Controls.Add(card);
            y += card.Height + Ui.S(22);

            var done = new FlatButton("Done", true).Fit(Ui.S(110));
            done.Location = new Point(x + W - done.Width, y);
            done.Click += (s, e) => Close();
            Controls.Add(done);
            CancelButton = done;

            var uninstall = new PassLabel { Text = "Uninstall", AutoSize = true, Font = Theme.Small, ForeColor = Theme.Muted,
                                            BackColor = Theme.Bg, Cursor = Cursors.Hand };
            uninstall.Location = new Point(x, y + (done.Height - TextRenderer.MeasureText("Uninstall", Theme.Small).Height) / 2);
            uninstall.MouseEnter += (s, e) => uninstall.ForeColor = Theme.Text;
            uninstall.MouseLeave += (s, e) => uninstall.ForeColor = Theme.Muted;
            uninstall.Click += (s, e) => Uninstall();
            Controls.Add(uninstall);
            y += done.Height + pad;

            ClientSize = new Size(W + 2 * pad, y);
            RefreshList(-1);
            UpdateDetected();
            FormClosing += (s, e) => SaveSettings();
        }

        void Uninstall()
        {
            if (MessageBox.Show(this, "Remove Riot Account Switcher and your saved accounts from this PC?",
                                "Uninstall", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            Installer.Uninstall();
            Application.Exit();
        }

        void UpdateDetected()
        {
            string p = path.Box.Text.Trim();
            if (p.Length > 0)
                detected.Text = File.Exists(p) ? "Using the file below." : "That file doesn't exist. Clear the box to auto-detect.";
            else
            {
                string found = RiotClient.FindClient(null);
                detected.Text = found != null ? "Found automatically: " + found : "Not found automatically. Use Browse to pick RiotClientServices.exe.";
            }
        }

        void Browse()
        {
            using (var d = new OpenFileDialog { Filter = "Riot Client|RiotClientServices.exe|Programs|*.exe", Title = "Find RiotClientServices.exe" })
                if (d.ShowDialog(this) == DialogResult.OK) path.Box.Text = d.FileName;
        }

        public void RefreshList(int select)
        {
            list.BeginUpdate();
            list.Items.Clear();
            foreach (var a in accounts) list.Items.Add(a);
            if (select >= 0 && select < list.Items.Count) list.SelectedIndex = select;
            else if (list.Items.Count > 0) list.SelectedIndex = 0;
            list.EndUpdate();
            list.Invalidate();
            UpdateButtons();
        }

        void UpdateButtons()
        {
            int i = list.SelectedIndex;
            editBtn.Enabled = removeBtn.Enabled = i >= 0;
            upBtn.Enabled = i > 0;
            downBtn.Enabled = i >= 0 && i < accounts.Count - 1;
        }

        void Commit(int select)
        {
            try { Store.SaveAccounts(accounts); }
            catch (Exception ex) { MessageBox.Show(this, "Couldn't save accounts: " + ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Error); }
            RefreshList(select);
        }

        void AddAccount()
        {
            using (var d = new AccountDialog(null))
                if (d.ShowDialog(this) == DialogResult.OK) { accounts.Add(d.Result); Commit(accounts.Count - 1); }
        }

        void EditSelected()
        {
            int i = list.SelectedIndex;
            if (i < 0) return;
            using (var d = new AccountDialog(accounts[i]))
                if (d.ShowDialog(this) == DialogResult.OK)
                {
                    if (settings.LastUsed == accounts[i].Display) settings.LastUsed = d.Result.Display;
                    accounts[i] = d.Result;
                    Commit(i);
                }
        }

        void RemoveSelected()
        {
            int i = list.SelectedIndex;
            if (i < 0) return;
            if (MessageBox.Show(this, "Remove " + accounts[i].Display + "?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            accounts.RemoveAt(i);
            Commit(Math.Min(i, accounts.Count - 1));
        }

        void MoveSelected(int dir)
        {
            int i = list.SelectedIndex, j = i + dir;
            if (i < 0 || j < 0 || j >= accounts.Count) return;
            var t = accounts[i]; accounts[i] = accounts[j]; accounts[j] = t;
            Commit(j);
        }

        void SaveSettings()
        {
            if (Preview.Active) return;
            settings.DelaySeconds = delay.Value;
            settings.ClientPath = path.Box.Text.Trim();
            Store.SaveSettings(settings);
            try { if (startup.Checked != Startup.IsEnabled()) Startup.Set(startup.Checked); } catch { }
        }
    }

    // ------------------------------------------------------------------ tray app

    class TrayApp : ApplicationContext
    {
        readonly NotifyIcon tray;
        readonly ContextMenuStrip menu;
        readonly Control ui;   // used to marshal back to the UI thread
        readonly Settings settings;
        readonly List<Account> accounts;
        ManageForm manage;
        bool busy;

        public TrayApp(bool showWindow)
        {
            ui = new Control();
            IntPtr force = ui.Handle;
            settings = Store.LoadSettings();
            accounts = LoadAccounts();

            menu = CreateMenu();
            menu.Opening += (s, e) =>
            {
                FillMenu(menu, accounts, settings.LastUsed, busy, StartSignIn, ShowManage,
                         () => { tray.Visible = false; Application.Exit(); });
                e.Cancel = false;
            };

            tray = new NotifyIcon { Icon = Icons.App, Text = "Riot Account Switcher", ContextMenuStrip = menu, Visible = true };
            Application.ApplicationExit += (s, e) => { tray.Visible = false; tray.Dispose(); };
            tray.MouseUp += (s, e) =>
            {
                if (e.Button != MouseButtons.Left) return;
                // Show the same menu on left-click.
                MethodInfo mi = typeof(NotifyIcon).GetMethod("ShowContextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
                if (mi != null) mi.Invoke(tray, null);
            };

            if (showWindow || accounts.Count == 0) ui.BeginInvoke((Action)ShowManage);
        }

        public static ContextMenuStrip CreateMenu()
        {
            var m = new ContextMenuStrip
            {
                Renderer = new MenuRenderer(),
                BackColor = Theme.Surface,
                ForeColor = Theme.Text,
                Font = Theme.Body,
                ShowImageMargin = true,
                ShowCheckMargin = false,
                ShowItemToolTips = true,
                ImageScalingSize = new Size(Ui.S(26), Ui.S(26)),
                Padding = new Padding(0, Ui.S(6), 0, Ui.S(6)),
                MinimumSize = new Size(Ui.S(240), 0)
            };
            m.HandleCreated += (s, e) => Theme.RoundCorners(m.Handle);
            return m;
        }

        public static void FillMenu(ContextMenuStrip menu, List<Account> accounts, string lastUsed, bool busy,
                                    Action<Account> pick, Action manage, Action exit)
        {
            foreach (ToolStripItem old in menu.Items) if (old.Image != null) old.Image.Dispose();
            menu.Items.Clear();
            var pad = new Padding(0, Ui.S(5), 0, Ui.S(5));

            menu.Items.Add(new ToolStripMenuItem(busy ? "SIGNING IN…" : "SWITCH ACCOUNT") { Enabled = false, Font = Theme.Caps, Padding = pad });
            if (accounts.Count == 0)
                menu.Items.Add(new ToolStripMenuItem("Add your accounts…", null, (s, e) => manage()) { Padding = pad });
            foreach (var a in accounts)
            {
                Account acct = a;
                bool last = acct.Display == lastUsed;
                var item = new ToolStripMenuItem(acct.Display, Theme.Avatar(acct.Display, Ui.S(26)))
                {
                    Enabled = !busy,
                    Font = Theme.BodyBold,
                    ToolTipText = acct.Username,
                    Padding = pad,
                    ShortcutKeyDisplayString = last ? "●  last used" : null
                };
                item.Click += (s, e) => pick(acct);
                menu.Items.Add(item);
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Manage accounts…", null, (s, e) => manage()) { Padding = pad });
            menu.Items.Add(new ToolStripMenuItem("Exit", null, (s, e) => exit()) { Padding = pad });
        }

        static List<Account> LoadAccounts()
        {
            try { return Store.LoadAccounts(); }
            catch (Exception ex)
            {
                MessageBox.Show("Couldn't read your saved accounts (" + ex.Message + "). You'll need to add them again.",
                                "Riot Account Switcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return new List<Account>();
            }
        }

        void ShowManage()
        {
            if (manage != null && !manage.IsDisposed) { manage.Activate(); return; }
            manage = new ManageForm(accounts, settings);
            manage.FormClosed += (s, e) => manage = null;
            manage.Show();
            manage.Activate();
        }

        void Balloon(string title, string text, ToolTipIcon icon)
        {
            tray.ShowBalloonTip(4000, title, text, icon);
        }

        void StartSignIn(Account a)
        {
            if (busy) return;
            if (RiotClient.GameRunning() &&
                MessageBox.Show("A Riot game is open. Close it and switch to " + a.Display + "?", "Riot Account Switcher",
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                return;

            busy = true;
            string display = a.Display, user = a.Username, pwd = a.Password, path = settings.ClientPath;
            int delay = settings.DelaySeconds;
            Balloon("Switching to " + display, "Hands off the keyboard for a few seconds while I sign in.", ToolTipIcon.Info);

            var t = new Thread(() =>
            {
                string err;
                try { err = RiotClient.SignIn(path, user, pwd, delay); }
                catch (Exception ex) { err = ex.Message; }
                ui.BeginInvoke((Action)(() =>
                {
                    busy = false;
                    if (err == null)
                    {
                        settings.LastUsed = display;
                        Store.SaveSettings(settings);
                        if (manage != null && !manage.IsDisposed) manage.RefreshList(-1);
                        Balloon("Signing in as " + display, "Details entered. The Riot Client is logging you in.", ToolTipIcon.Info);
                    }
                    else Balloon("Couldn't sign in as " + display, err, ToolTipIcon.Warning);
                }));
            });
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
        }
    }

    // ------------------------------------------------------------------ entry point

    // ------------------------------------------------------------------ install / uninstall

    static class Installer
    {
        public static string Dir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Riot Account Switcher"); }
        }
        public static string InstalledExe { get { return Path.Combine(Dir, "RiotAccountSwitcher.exe"); } }
        static string Shortcut
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Riot Account Switcher.lnk"); }
        }
        static string DataDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RiotSwitcher"); }
        }

        public static bool IsInstalledCopy()
        {
            return string.Equals(Path.GetFullPath(Application.ExecutablePath), Path.GetFullPath(InstalledExe),
                                 StringComparison.OrdinalIgnoreCase);
        }

        // Per-user install: no admin rights needed.
        public static void Install(bool startWithWindows)
        {
            Directory.CreateDirectory(Dir);
            File.Copy(Application.ExecutablePath, InstalledExe, true);
            CreateShortcut(Shortcut, InstalledExe);
            Startup.Set(startWithWindows, InstalledExe);
        }

        public static void Uninstall()
        {
            try { Startup.Set(false); } catch { }
            try { if (File.Exists(Shortcut)) File.Delete(Shortcut); } catch { }
            try { if (Directory.Exists(DataDir)) Directory.Delete(DataDir, true); } catch { }
            if (Directory.Exists(Dir))
            {
                // The running exe can't delete itself, so remove the folder a moment after we exit.
                Process.Start(new ProcessStartInfo("cmd.exe",
                    "/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"" + Dir + "\"")
                    { CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden });
            }
        }

        static void CreateShortcut(string path, string target)
        {
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            object shell = Activator.CreateInstance(t);
            try
            {
                object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, shell, new object[] { path });
                Type lt = lnk.GetType();
                lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
                lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(target) });
                lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "Switch between Riot accounts" });
                lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                Marshal.FinalReleaseComObject(lnk);
            }
            finally { Marshal.FinalReleaseComObject(shell); }
        }
    }

    class InstallForm : ThemedForm
    {
        readonly Toggle startup;
        public bool StartWithWindows { get { return startup.Checked; } }

        public InstallForm() : base("Install Riot Account Switcher", false)
        {
            ShowInTaskbar = true;
            int pad = Ui.S(28), W = Ui.S(400), x = pad, y = pad + Ui.S(6);

            var logo = new PictureBox { Image = Icons.Draw(Ui.S(64)), Size = new Size(Ui.S(64), Ui.S(64)), BackColor = Theme.Bg };
            logo.Location = new Point(x + (W - logo.Width) / 2, y);
            Controls.Add(logo);
            y += logo.Height + Ui.S(16);

            Label title = Ui.AddLabel(this, "Riot Account Switcher", Theme.Title, Theme.Text, Point.Empty);
            title.Location = new Point(x + (W - title.PreferredWidth) / 2, y);
            y += title.PreferredHeight + Ui.S(4);
            Label sub = Ui.AddLabel(this, "Switch between your Riot accounts with one click.", Theme.Body, Theme.Muted, Point.Empty);
            sub.Location = new Point(x + (W - sub.PreferredWidth) / 2, y);
            y += sub.PreferredHeight + Ui.S(22);

            var card = new Card { Location = new Point(x, y), Width = W };
            int cx = Ui.S(18), cw = W - 2 * cx, cy = Ui.S(16);
            Ui.AddLabel(card, "Install for your Windows user", Theme.BodyBold, Theme.Text, new Point(cx, cy));
            Ui.AddLabel(card, "No admin rights needed. Adds it to the Start menu.", Theme.Small, Theme.Muted, new Point(cx, cy + Ui.S(22)));
            cy += Ui.S(42) + Ui.S(16);
            card.Dividers.Add(cy);
            cy += Ui.S(16);
            startup = new Toggle { Checked = true };
            startup.Location = new Point(cx + cw - startup.Width, cy + Ui.S(9));
            card.Controls.Add(startup);
            Ui.AddLabel(card, "Start with Windows", Theme.BodyBold, Theme.Text, new Point(cx, cy));
            Ui.AddLabel(card, "Keeps the switcher in your tray, ready to use.", Theme.Small, Theme.Muted, new Point(cx, cy + Ui.S(22)));
            cy += Ui.S(42) + Ui.S(16);
            card.Height = cy;
            Controls.Add(card);
            y += card.Height + Ui.S(24);

            var install = new FlatButton("Install", true).Fit(Ui.S(120));
            var justRun = new FlatButton("Just run it", false).Fit(Ui.S(120));
            install.Location = new Point(x + W - install.Width, y);
            justRun.Location = new Point(install.Left - Ui.S(8) - justRun.Width, y);
            install.DialogResult = DialogResult.OK;
            justRun.DialogResult = DialogResult.Ignore;
            Controls.Add(install); Controls.Add(justRun);
            AcceptButton = install;
            y += install.Height + pad;

            ClientSize = new Size(W + 2 * pad, y);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            if (args.Length == 2 && args[0] == "--make-icon") { Icons.WriteIco(args[1]); return; }

            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Ui.Init();
            Theme.Init();

            if (args.Length == 2 && args[0] == "--render-ui") { Preview.Render(args[1]); return; }

            bool first;
            var mutex = new Mutex(true, @"Local\RiotAccountSwitcher.SingleInstance", out first);
            if (!first)
            {
                MessageBox.Show("Riot Account Switcher is already running. Look for its icon by the clock.\n\n" +
                                "To install a new version, right-click the icon, choose Exit, then open the new file again.",
                                "Riot Account Switcher", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            // Quiet install/uninstall from the command line.
            if (args.Contains("--install")) { Installer.Install(!args.Contains("--no-startup")); return; }
            if (args.Contains("--uninstall")) { Installer.Uninstall(); return; }

            // First launch from a download: offer to install to a fixed place with a Start menu entry.
            Settings settings = Store.LoadSettings();
            if (!Installer.IsInstalledCopy() && !settings.SkipInstallPrompt)
            {
                using (var f = new InstallForm())
                {
                    DialogResult r = f.ShowDialog();
                    if (r == DialogResult.OK)
                    {
                        try
                        {
                            Installer.Install(f.StartWithWindows);
                            mutex.Dispose();   // let the installed copy take over
                            Process.Start(new ProcessStartInfo(Installer.InstalledExe, "--show") { UseShellExecute = true });
                            return;
                        }
                        catch (Exception ex)
                        {
                            MessageBox.Show("Couldn't install (" + ex.Message + "). Running from here instead.",
                                            "Riot Account Switcher", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }
                    else if (r == DialogResult.Ignore)
                    {
                        settings.SkipInstallPrompt = true;
                        Store.SaveSettings(settings);
                    }
                    else return;   // closed with X
                }
            }

            Application.Run(new TrayApp(args.Contains("--show")));
            GC.KeepAlive(mutex);
        }
    }

    // Renders the windows to PNGs (used to check the layout during development).
    static class Preview
    {
        public static bool Active;

        public static void Render(string dir)
        {
            Active = true;
            Directory.CreateDirectory(dir);
            var sample = new List<Account> {
                new Account { Label = "Main", Username = "player_one", Password = "x" },
                new Account { Label = "Smurf", Username = "player_two", Password = "x" },
                new Account { Label = "Alt", Username = "player_three", Password = "x" } };
            var settings = new Settings { LastUsed = "Main" };
            Shot(new ManageForm(sample, settings), Path.Combine(dir, "manage.png"));
            Shot(new ManageForm(new List<Account>(), settings), Path.Combine(dir, "manage-empty.png"));
            Shot(new AccountDialog(sample[1]), Path.Combine(dir, "account.png"));
            Shot(new InstallForm(), Path.Combine(dir, "install.png"));

            var menu = TrayApp.CreateMenu();
            TrayApp.FillMenu(menu, sample, "Main", false, a => { }, () => { }, () => { });
            menu.Show(new Point(-20000, -20000));
            Application.DoEvents();
            using (var bmp = new Bitmap(menu.Width, menu.Height))
            {
                menu.DrawToBitmap(bmp, new Rectangle(0, 0, menu.Width, menu.Height));
                bmp.Save(Path.Combine(dir, "menu.png"), ImageFormat.Png);
            }
            menu.Close();
        }

        static void Shot(Form f, string path)
        {
            f.StartPosition = FormStartPosition.Manual;
            f.Location = new Point(-20000, -20000);
            f.ShowInTaskbar = false;
            f.Show();
            Application.DoEvents();
            using (var bmp = new Bitmap(f.Width, f.Height))
            {
                f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height));
                bmp.Save(path, ImageFormat.Png);
            }
            f.Dispose();
        }
    }
}
