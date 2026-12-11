using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace ViberSwitcher
{
    /// <summary>
    /// Profile storage. Every profile lives in %APPDATA%\ViberProfiles\profiles\&lt;name&gt;;
    /// %APPDATA%\ViberPC (the folder Viber reads) is a junction to the active profile.
    /// </summary>
    static class Core
    {
        static string Env(string var, Environment.SpecialFolder f)
        {
            var v = Environment.GetEnvironmentVariable(var);
            return string.IsNullOrEmpty(v) ? Environment.GetFolderPath(f) : v;
        }

        public static readonly string ViberDir = Path.Combine(Env("LOCALAPPDATA", Environment.SpecialFolder.LocalApplicationData), "Viber");
        public static readonly string ViberExe = Path.Combine(ViberDir, "Viber.exe");
        static readonly string AppData = Env("APPDATA", Environment.SpecialFolder.ApplicationData);
        public static readonly string Live = Path.Combine(AppData, "ViberPC");
        public static readonly string Root = Path.Combine(AppData, "ViberProfiles");
        public static readonly string Store = Path.Combine(Root, "profiles");
        static readonly string ActiveFile = Path.Combine(Root, "active.txt");
        public static readonly string LogFile = Path.Combine(Root, "switcher.log");
        static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);

        public static void Log(string msg)
        {
            try
            {
                Directory.CreateDirectory(Root);
                File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {msg}\r\n", Utf8);
            }
            catch { }
        }

        // ---------- profiles ----------

        public static string GetActive()
        {
            try { return File.Exists(ActiveFile) ? File.ReadAllText(ActiveFile).Trim().Trim('﻿') : ""; }
            catch { return ""; }
        }

        static void SetActive(string name)
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(ActiveFile, name, Utf8);
        }

        public static List<string> GetProfiles()
        {
            var list = Directory.Exists(Store)
                ? Directory.GetDirectories(Store).Select(Path.GetFileName).Where(n => !n.EndsWith(".~rename")).ToList()
                : new List<string>();
            var a = GetActive();
            if (a != "" && !list.Contains(a)) list.Add(a);
            list.Sort(StringComparer.CurrentCultureIgnoreCase);
            return list;
        }

        public static string DirOf(string name)
        {
            var stored = Path.Combine(Store, name);
            if (Directory.Exists(stored)) return stored;
            return name == GetActive() && Directory.Exists(Live) ? Live : stored;   // not migrated to the junction layout yet
        }

        /// <summary>First run: Viber is already signed in, but that account has no profile name yet.</summary>
        public static bool NeedsInit => GetActive() == "" && Directory.Exists(Live) && !IsLink(Live);

        public static string LivePhone => PhoneIn(Live);

        public static void InitCurrent(string name) => Locked(() =>
        {
            Validate(name);
            if (GetActive() != "") return;
            SetActive(name);
            Log($"Current Viber account saved as profile \"{name}\"");
        });

        public static string PhoneOf(string name) => PhoneIn(DirOf(name));

        /// <summary>The phone number is taken from the account subfolder name (Viber names it after the number).</summary>
        static string PhoneIn(string d)
        {
            try
            {
                if (!Directory.Exists(d)) return "";
                var p = Directory.GetDirectories(d).Select(Path.GetFileName)
                    .FirstOrDefault(x => x.Length >= 9 && x.All(char.IsDigit));
                return p == null ? "" : FormatPhone(p);
            }
            catch { return ""; }
        }

        static string FormatPhone(string d) =>
            d.Length == 12 && d.StartsWith("380")
                ? $"+380 {d.Substring(3, 2)} {d.Substring(5, 3)} {d.Substring(8, 2)} {d.Substring(10, 2)}"
                : "+" + d;

        public static void Validate(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new Exception("Profile name is empty.");
            if (name.Length > 60) throw new Exception("Profile name is too long.");
            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name.Contains("%"))
                throw new Exception($"Name \"{name}\" contains invalid characters ( \\ / : * ? \" < > | % ).");
            if (name.EndsWith(".") || name.EndsWith(" ")) throw new Exception("Name cannot end with a dot or a space.");
        }

        // ---------- operations (guarded by a shared mutex, also against parallel runs from shortcuts) ----------

        static void Locked(Action a)
        {
            using (var m = new Mutex(false, @"Local\ViberSwitcher"))
            {
                bool got;
                try { got = m.WaitOne(0); } catch (AbandonedMutexException) { got = true; }
                if (!got) throw new Exception("Another operation is in progress, please wait.");
                try { a(); } finally { m.ReleaseMutex(); }
            }
        }

        public static void Switch(string name) => Locked(() =>
        {
            Validate(name);
            var active = GetActive();
            if (name == active && IsLink(Live) && ViberRunning()) { StartViber(); return; }   // just bring the window up
            if (!Directory.Exists(Path.Combine(Store, name)) && !(name == active && Directory.Exists(Live)))
                throw new Exception($"Profile \"{name}\" not found.");

            var sw = Stopwatch.StartNew();
            StopViber();
            long tStop = sw.ElapsedMilliseconds;

            EnsureLayout();
            try { LinkTo(name); }
            catch
            {   // roll back: point the junction to the previous profile again
                try { if (!Directory.Exists(Live) && active != "" && Directory.Exists(Path.Combine(Store, active))) CreateJunction(Live, Path.Combine(Store, active)); } catch { }
                throw;
            }
            SetActive(name);
            long tLink = sw.ElapsedMilliseconds - tStop;

            var tStart = StartViberTimed();
            Log($"Switched: \"{active}\" -> \"{name}\"  [close Viber {tStop} ms, relink {tLink} ms, start Viber {tStart}]");
        });

        public static void AddNew(string name) => Locked(() =>
        {
            Validate(name);
            if (GetProfiles().Contains(name, StringComparer.OrdinalIgnoreCase)) throw new Exception($"Profile \"{name}\" already exists.");
            StopViber();
            EnsureLayout();
            Directory.CreateDirectory(Path.Combine(Store, name));
            LinkTo(name);
            SetActive(name);
            Log($"Creating new profile \"{name}\"");
            StartViber();
        });

        public static void Rename(string oldName, string newName) => Locked(() =>
        {
            Validate(newName);
            if (oldName == newName) return;
            if (GetProfiles().Any(p => p != oldName && string.Equals(p, newName, StringComparison.OrdinalIgnoreCase)))
                throw new Exception($"Profile \"{newName}\" already exists.");

            bool isActive = GetActive() == oldName, restart = false;
            if (isActive)
            {   // Viber holds the active profile folder open — close it while renaming
                restart = ViberRunning();
                StopViber();
                EnsureLayout();
                RemoveLink();
            }
            var from = Path.Combine(Store, oldName);
            var to = Path.Combine(Store, newName);
            if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
            {   // case-only rename — go through a temporary name
                MoveDir(from, from + ".~rename"); MoveDir(from + ".~rename", to);
            }
            else MoveDir(from, to);
            if (isActive) { LinkTo(newName); SetActive(newName); if (restart) StartViber(); }
            Log($"Renamed profile \"{oldName}\" -> \"{newName}\"");
        });

        public static void Delete(string name) => Locked(() =>
        {
            if (name == GetActive()) throw new Exception("The active profile cannot be deleted. Switch to another account first.");
            var dir = Path.Combine(Store, name);
            if (!Directory.Exists(dir) || IsLink(dir)) throw new Exception($"Profile \"{name}\" not found.");
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(dir,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Log($"Deleted profile \"{name}\" (moved to Recycle Bin)");
        });

        // ---------- ViberPC junction ----------

        public static bool IsLink(string path)
        {
            try { return Directory.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
            catch { return false; }
        }

        /// <summary>Migration: if ViberPC is a regular folder, move it into the store. Viber must be closed.</summary>
        static void EnsureLayout()
        {
            Directory.CreateDirectory(Store);
            WriteReadme();
            if (!Directory.Exists(Live) || IsLink(Live)) return;
            var active = GetActive();
            if (active == "") throw new Exception("Unknown active profile (active.txt is missing).");
            var dest = Path.Combine(Store, active);
            if (Directory.Exists(dest))
                throw new Exception($"Conflict: both the ViberPC folder and profile \"{active}\" exist. Please resolve it manually in {Root}.");
            MoveDir(Live, dest);
            Log($"Profile \"{active}\" moved to the store, ViberPC is now a junction");
        }

        static void LinkTo(string name)
        {
            var target = Path.Combine(Store, name);
            if (!Directory.Exists(target)) throw new Exception($"Profile \"{name}\" not found.");
            RemoveLink();
            CreateJunction(Live, target);
        }

        /// <summary>Removes only the ViberPC junction itself (non-recursive!) — profile data is not touched.</summary>
        static void RemoveLink()
        {
            if (!Directory.Exists(Live)) return;
            if (!IsLink(Live)) throw new Exception("ViberPC is a regular folder, not a junction; refusing to delete it.");
            Retry(() => Directory.Delete(Live, false), "Could not remove the ViberPC junction");
        }

        static void CreateJunction(string link, string target)
        {
            var oem = Encoding.GetEncoding(System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage);
            var psi = new ProcessStartInfo("cmd.exe", $"/d /c mklink /J \"{link}\" \"{target}\"")
            {
                CreateNoWindow = true, UseShellExecute = false,
                RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = oem, StandardErrorEncoding = oem,
            };
            using (var p = Process.Start(psi))
            {
                var err = p.StandardError.ReadToEnd();
                p.StandardOutput.ReadToEnd();
                p.WaitForExit();
                if (p.ExitCode != 0 || !IsLink(link)) throw new Exception("Could not create the ViberPC junction: " + err.Trim());
            }
        }

        static void WriteReadme()
        {
            var f = Path.Combine(Root, "README.txt");
            if (File.Exists(f)) return;
            File.WriteAllText(f,
                "Viber Switcher profiles are stored here: one folder per account inside \"profiles\".\r\n" +
                "%APPDATA%\\ViberPC is a junction pointing to the active profile folder.\r\n\r\n" +
                "Before uninstalling or reinstalling Viber, back up the \"profiles\" folder:\r\n" +
                "the uninstaller may delete the contents of ViberPC, i.e. the active profile.\r\n", Utf8);
        }

        static void MoveDir(string from, string to)
        {
            if (Directory.Exists(to)) throw new Exception($"Folder already exists: {to}");
            Retry(() => Directory.Move(from, to), $"Could not move \"{from}\" -> \"{to}\"");
        }

        static void Retry(Action a, string what)
        {   // files may stay locked for a moment after Viber exits
            var sw = Stopwatch.StartNew();
            while (true)
            {
                try { a(); return; }
                catch (Exception e)
                {
                    if (sw.ElapsedMilliseconds > 15000) throw new Exception($"{what}: {e.Message}");
                    Thread.Sleep(300);
                }
            }
        }

        // ---------- Viber process ----------

        static readonly string[] ProcNames = { "Viber", "QtWebEngineProcess", "sentry-crash" };

        static List<Process> ViberProcs()
        {
            var r = new List<Process>();
            foreach (var n in ProcNames)
                foreach (var p in Process.GetProcessesByName(n))
                {
                    try
                    {
                        if (p.MainModule.FileName.StartsWith(ViberDir + "\\", StringComparison.OrdinalIgnoreCase)) { r.Add(p); continue; }
                    }
                    catch { }
                    p.Dispose();
                }
            return r;
        }

        static bool ViberRunning()
        {
            var l = ViberProcs();
            l.ForEach(p => p.Dispose());
            return l.Count > 0;
        }

        /// <summary>
        /// Viber lives in the tray without a main window, so a graceful close never reaches it — kill it right away.
        /// Its SQLite databases run in WAL mode and survive this without data loss.
        /// </summary>
        static void StopViber()
        {
            var procs = ViberProcs();
            if (procs.Count == 0) return;
            foreach (var p in procs.OrderBy(p => p.ProcessName == "Viber" ? 0 : 1))
                using (p) try { p.Kill(); } catch { }
            var sw = Stopwatch.StartNew();
            while (ViberRunning())
            {
                if (sw.ElapsedMilliseconds > 15000) throw new Exception("Could not close Viber.");
                Thread.Sleep(100);
            }
        }

        static Process StartViber()
        {
            if (!File.Exists(ViberExe)) throw new Exception($"Viber not found: {ViberExe}");
            return Process.Start(new ProcessStartInfo(ViberExe) { UseShellExecute = true, WorkingDirectory = ViberDir });
        }

        /// <summary>Starts Viber and waits for its window to appear (timing for the log).</summary>
        static string StartViberTimed()
        {
            var sw = Stopwatch.StartNew();
            StartViber()?.Dispose();
            while (sw.ElapsedMilliseconds < 30000)
            {
                Thread.Sleep(200);
                foreach (var p in Process.GetProcessesByName("Viber"))
                    using (p) if (p.MainWindowHandle != IntPtr.Zero) return $"{sw.ElapsedMilliseconds} ms";
            }
            return "no window within 30 s";
        }

        // ---------- desktop shortcuts ----------

        const string Prefix = "Viber - ";
        static string Desktop => Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        public static string ShortcutPath(string name) => Path.Combine(Desktop, Prefix + name + ".lnk");

        static dynamic Shell() => Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell"));

        static void MakeLnk(string path, string args, string desc, string icon)
        {
            dynamic l = Shell().CreateShortcut(path);
            l.TargetPath = Application.ExecutablePath;
            l.Arguments = args;
            l.WorkingDirectory = Path.GetDirectoryName(Application.ExecutablePath);
            l.IconLocation = icon;
            l.Description = desc;
            l.Save();
        }

        /// <summary>Was the shortcut created by this app (or its older script version)? Other shortcuts are left alone.</summary>
        static bool IsOurs(string lnk)
        {
            try
            {
                dynamic l = Shell().CreateShortcut(lnk);
                string target = l.TargetPath, args = l.Arguments;
                return string.Equals(Path.GetFileName(target), "ViberSwitcher.exe", StringComparison.OrdinalIgnoreCase)
                    || (args ?? "").IndexOf("ViberSwitcher.ps1", StringComparison.OrdinalIgnoreCase) >= 0;
            }
            catch { return false; }
        }

        public static void ProfileShortcut(string name) =>
            MakeLnk(ShortcutPath(name), $"--switch \"{name}\"", $"Switch Viber to \"{name}\"",
                    File.Exists(ViberExe) ? ViberExe + ",0" : Application.ExecutablePath + ",0");

        public static bool RemoveShortcut(string name)
        {
            var p = ShortcutPath(name);
            if (File.Exists(p) && IsOurs(p)) { File.Delete(p); return true; }
            return false;
        }

        public static void RecreateShortcuts()
        {
            foreach (var f in Directory.GetFiles(Desktop, "*.lnk"))
                if (IsOurs(f)) File.Delete(f);
            foreach (var n in GetProfiles()) ProfileShortcut(n);
            MakeLnk(Path.Combine(Desktop, "Viber Switcher.lnk"), "", "Viber Switcher — switch Viber accounts",
                    Application.ExecutablePath + ",0");
        }
    }

    static class Settings
    {
        static readonly string File_ = Path.Combine(Core.Root, "settings.ini");
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        const string RunName = "ViberSwitcher";

        static Dictionary<string, string> Read()
        {
            var d = new Dictionary<string, string>();
            try
            {
                if (File.Exists(File_))
                    foreach (var line in File.ReadAllLines(File_))
                    {
                        var i = line.IndexOf('=');
                        if (i > 0) d[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
            }
            catch { }
            return d;
        }

        static void Write(string key, string val)
        {
            var d = Read(); d[key] = val;
            Directory.CreateDirectory(Core.Root);
            File.WriteAllLines(File_, d.Select(kv => kv.Key + "=" + kv.Value));
        }

        public static bool Hotkeys
        {
            get => !Read().TryGetValue("hotkeys", out var v) || v != "0";
            set => Write("hotkeys", value ? "1" : "0");
        }

        static string RunValue => $"\"{Application.ExecutablePath}\" --tray";

        public static bool Autostart
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return k?.GetValue(RunName) != null; }
            set
            {
                using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                    if (value) k.SetValue(RunName, RunValue); else k.DeleteValue(RunName, false);
            }
        }

        /// <summary>If the exe was moved to another folder, update the autostart path.</summary>
        public static void FixAutostartPath()
        {
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(RunKey, true))
                    if (k?.GetValue(RunName) is string v && v != RunValue) k.SetValue(RunName, RunValue);
            }
            catch { }
        }
    }
}
