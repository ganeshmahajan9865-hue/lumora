using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Lumora.Models;
using Microsoft.Win32;

namespace Lumora.Services
{
    public static class RecentAppsService
    {
        private static readonly Dictionary<string, string> KnownFolderMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "{6D809377-6AF0-444B-8957-A3773F02200E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) },
            { "{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86) },
            { "{905E63B6-C1BF-494E-B29C-65B732D3D21A}", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles) },
            { "{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}", Environment.GetFolderPath(Environment.SpecialFolder.System) },
            { "{F38BF404-1D43-42F2-9305-67DE0B28FC23}", Environment.GetFolderPath(Environment.SpecialFolder.Windows) },
            { "{A77F5D77-2E2B-44C3-A6A2-ABA601054A51}", Environment.GetFolderPath(Environment.SpecialFolder.Programs) }
        };

        private static readonly HashSet<string> IgnoredNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "lumora", "svchost", "dwm", "conhost", "runtimebroker", "searchhost",
            "shellexperiencehost", "startmenuexperiencehost", "textinputhost",
            "applicationframehost", "sihost", "ctfmon", "dllhost", "rundll32",
            "taskhostw", "unins000", "uninstall", "setup", "installer", "msiexec",
            "cmd_helper", "elevation_service", "crashpad_handler", "systemsettings",
            "googleupdate", "googleinstaller", "googlecrashhandler", "microsoftedgeupdate",
            "onenoteim", "pickerhost", "consent", "smartscreen", "lockapp", "widgets"
        };

        private static readonly Dictionary<string, string> FriendlyNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            { "code", "VS Code" },
            { "msedge", "Edge" },
            { "chrome", "Chrome" },
            { "firefox", "Firefox" },
            { "brave", "Brave" },
            { "explorer", "File Explorer" },
            { "windowsterminal", "Terminal" },
            { "wt", "Terminal" },
            { "powershell", "PowerShell" },
            { "cmd", "CMD" },
            { "notepad", "Notepad" },
            { "calc", "Calculator" },
            { "calculatorapp", "Calculator" },
            { "winword", "Word" },
            { "excel", "Excel" },
            { "powerpnt", "PowerPoint" },
            { "outlook", "Outlook" },
            { "olk", "Outlook" },
            { "teams", "Teams" },
            { "ms-teams", "Teams" },
            { "discord", "Discord" },
            { "spotify", "Spotify" },
            { "slack", "Slack" },
            { "telegram", "Telegram" },
            { "whatsapp", "WhatsApp" },
            { "whatsapp.root", "WhatsApp" },
            { "mspcmanager", "PC Manager" },
            { "cleanmgr", "Disk Cleanup" },
            { "vlc", "VLC Player" },
            { "notion", "Notion" },
            { "obsidian", "Obsidian" },
            { "figma", "Figma" },
            { "postman", "Postman" },
            { "devenv", "Visual Studio" },
            { "snippingtool", "Snipping Tool" },
            { "mspaint", "Paint" },
            { "taskmgr", "Task Manager" },
            { "antigravity", "Antigravity" },
            { "chatgpt", "ChatGPT" },
            { "chatgpt classic", "ChatGPT" }
        };

        private static readonly Dictionary<string, ImageSource> IconCache = new Dictionary<string, ImageSource>(StringComparer.OrdinalIgnoreCase);

        public static ImageSource ConvertToGlassWhiteIcon(ImageSource source)
        {
            return ConvertToTintedIcon(source, System.Windows.Media.Color.FromRgb(255, 255, 255));
        }

        public static ImageSource ConvertToTintedIcon(ImageSource source, System.Windows.Media.Color tint)
        {
            BitmapSource bmp = source as BitmapSource;
            if (bmp == null) return source;
            try
            {
                FormatConvertedBitmap converted = new FormatConvertedBitmap(bmp, System.Windows.Media.PixelFormats.Bgra32, null, 0);
                int w = converted.PixelWidth;
                int h = converted.PixelHeight;
                int stride = w * 4;
                byte[] pixels = new byte[stride * h];
                converted.CopyPixels(pixels, stride, 0);

                for (int i = 0; i < pixels.Length; i += 4)
                {
                    byte a = pixels[i + 3];
                    if (a < 12)
                    {
                        pixels[i] = 0; pixels[i + 1] = 0; pixels[i + 2] = 0; pixels[i + 3] = 0;
                        continue;
                    }
                    double luma = (0.299 * pixels[i + 2] + 0.587 * pixels[i + 1] + 0.114 * pixels[i]) / 255.0;
                    // For dark/colored tints (Paper theme), invert slightly so silhouettes read richly on white cards
                    bool isDarkTint = (tint.R + tint.G + tint.B) < 620;
                    double alphaBoost = isDarkTint
                        ? (0.22 + 0.78 * Math.Pow(1.0 - luma * 0.45, 1.15))
                        : (0.12 + 0.88 * Math.Pow(luma, 2.1));
                    byte outAlpha = (byte)Math.Min(255, Math.Max(0, (int)(a * alphaBoost)));
                    pixels[i] = tint.B;
                    pixels[i + 1] = tint.G;
                    pixels[i + 2] = tint.R;
                    pixels[i + 3] = outAlpha;
                }

                WriteableBitmap outBmp = new WriteableBitmap(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                outBmp.WritePixels(new Int32Rect(0, 0, w, h), pixels, stride, 0);
                outBmp.Freeze();
                return outBmp;
            }
            catch
            {
                return source;
            }
        }

        public static List<RecentAppEntry> GetCurrentlyRunningApps(int maxCount)
        {
            List<RecentAppEntry> running = new List<RecentAppEntry>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int currentPid = Process.GetCurrentProcess().Id;

            try
            {
                Process[] processes = Process.GetProcesses();
                foreach (Process p in processes)
                {
                    try
                    {
                        if (p.Id == currentPid) continue;
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        if (string.IsNullOrWhiteSpace(p.MainWindowTitle)) continue;

                        string procName = p.ProcessName;
                        if (string.IsNullOrEmpty(procName) || IgnoredNames.Contains(procName)) continue;

                        string exePath = null;
                        try { exePath = p.MainModule != null ? p.MainModule.FileName : null; } catch { }

                        string key = !string.IsNullOrEmpty(exePath) ? Path.GetFileNameWithoutExtension(exePath) : procName;
                        if (IgnoredNames.Contains(key)) continue;
                        if (seen.Contains(key)) continue;
                        seen.Add(key);

                        DateTime started = DateTime.Now.AddMinutes(-1);
                        try { started = p.StartTime; } catch { }

                        string friendly = !string.IsNullOrEmpty(exePath) ? GetFriendlyName(key, exePath) : GetFriendlyName(key, "");
                        running.Add(new RecentAppEntry
                        {
                            Name = friendly,
                            ExecutablePath = exePath,
                            WindowTitle = p.MainWindowTitle.Trim(),
                            Subtitle = p.MainWindowTitle.Trim(),
                            LastUsed = started,
                            IsRunning = true,
                            WindowHandle = p.MainWindowHandle,
                            ProcessId = p.Id,
                            Monogram = friendly.Length > 0 ? friendly.Substring(0, 1).ToUpperInvariant() : "A",
                            Icon = !string.IsNullOrEmpty(exePath) ? ExtractIcon(exePath) : null
                        });
                    }
                    catch { }
                    finally { p.Dispose(); }
                }
            }
            catch { }

            return running.OrderByDescending(r => r.LastUsed).Take(maxCount).ToList();
        }

        public static List<RecentAppEntry> GetRecentApps(int maxCount)
        {
            Dictionary<string, RecentAppEntry> byKey = new Dictionary<string, RecentAppEntry>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> runningNames = CollectRunningApps(byKey);
            CollectUserAssistApps(byKey, runningNames);

            if (byKey.Count < 6)
            {
                CollectFallbackApps(byKey);
            }

            List<RecentAppEntry> ordered = byKey.Values
                .OrderByDescending(a => a.IsRunning)
                .ThenByDescending(a => a.LastUsed)
                .GroupBy(a => a.Name, StringComparer.OrdinalIgnoreCase)
                .Select(g => g.First())
                .Take(maxCount)
                .ToList();

            foreach (RecentAppEntry entry in ordered)
            {
                entry.Subtitle = entry.IsRunning ? "Active now" : FormatRelativeTime(entry.LastUsed);
                if (string.IsNullOrEmpty(entry.Monogram) && !string.IsNullOrEmpty(entry.Name))
                {
                    entry.Monogram = entry.Name.Substring(0, 1).ToUpperInvariant();
                }
            }

            return ordered;
        }

        private static HashSet<string> CollectRunningApps(Dictionary<string, RecentAppEntry> byKey)
        {
            HashSet<string> running = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int currentPid = Process.GetCurrentProcess().Id;

            try
            {
                Process[] processes = Process.GetProcesses();
                foreach (Process p in processes)
                {
                    try
                    {
                        if (p.Id == currentPid) continue;
                        if (p.MainWindowHandle == IntPtr.Zero) continue;
                        if (string.IsNullOrEmpty(p.MainWindowTitle)) continue;

                        string procName = p.ProcessName;
                        if (string.IsNullOrEmpty(procName) || IgnoredNames.Contains(procName)) continue;

                        string exePath = null;
                        try
                        {
                            exePath = p.MainModule != null ? p.MainModule.FileName : null;
                        }
                        catch
                        {
                        }

                        if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath)) continue;

                        string key = Path.GetFileNameWithoutExtension(exePath);
                        if (IgnoredNames.Contains(key)) continue;

                        running.Add(key);
                        if (!byKey.ContainsKey(key))
                        {
                            DateTime started = DateTime.Now.AddMinutes(-5);
                            try { started = p.StartTime; } catch { }

                            byKey[key] = new RecentAppEntry
                            {
                                Name = GetFriendlyName(key, exePath),
                                ExecutablePath = exePath,
                                LastUsed = started,
                                IsRunning = true,
                                Icon = ExtractIcon(exePath)
                            };
                        }
                    }
                    catch
                    {
                    }
                    finally
                    {
                        p.Dispose();
                    }
                }
            }
            catch
            {
            }

            return running;
        }

        private static void CollectUserAssistApps(Dictionary<string, RecentAppEntry> byKey, HashSet<string> runningNames)
        {
            const string uaPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count";
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(uaPath))
                {
                    if (key == null) return;

                    foreach (string encodedName in key.GetValueNames())
                    {
                        try
                        {
                            string decoded = Rot13(encodedName);
                            if (string.IsNullOrEmpty(decoded)) continue;
                            if (!decoded.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;

                            byte[] raw = key.GetValue(encodedName) as byte[];
                            if (raw == null || raw.Length < 68) continue;

                            long fileTime = BitConverter.ToInt64(raw, 60);
                            if (fileTime <= 0) continue;

                            DateTime lastUsed;
                            try
                            {
                                lastUsed = DateTime.FromFileTime(fileTime);
                            }
                            catch
                            {
                                continue;
                            }

                            string expanded = ExpandKnownFolder(decoded);
                            if (!File.Exists(expanded)) continue;

                            string fileKey = Path.GetFileNameWithoutExtension(expanded);
                            if (string.IsNullOrEmpty(fileKey) || IgnoredNames.Contains(fileKey)) continue;
                            if (fileKey.IndexOf("update", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (fileKey.IndexOf("install", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (fileKey.IndexOf("setup", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            if (fileKey.IndexOf("crash", StringComparison.OrdinalIgnoreCase) >= 0) continue;

                            if (byKey.ContainsKey(fileKey))
                            {
                                if (lastUsed > byKey[fileKey].LastUsed)
                                {
                                    byKey[fileKey].LastUsed = lastUsed;
                                }
                                continue;
                            }

                            byKey[fileKey] = new RecentAppEntry
                            {
                                Name = GetFriendlyName(fileKey, expanded),
                                ExecutablePath = expanded,
                                LastUsed = lastUsed,
                                IsRunning = runningNames.Contains(fileKey),
                                Icon = ExtractIcon(expanded)
                            };
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }
        }

        private static void CollectFallbackApps(Dictionary<string, RecentAppEntry> byKey)
        {
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string sysDir = Environment.GetFolderPath(Environment.SpecialFolder.System);
            string[] candidates = new string[]
            {
                Path.Combine(winDir, "explorer.exe"),
                Path.Combine(sysDir, "notepad.exe"),
                Path.Combine(sysDir, "calc.exe"),
                Path.Combine(sysDir, "Taskmgr.exe"),
                Path.Combine(sysDir, "mspaint.exe"),
                Path.Combine(sysDir, "WindowsPowerShell\\v1.0\\powershell.exe")
            };

            int offset = 1;
            foreach (string path in candidates)
            {
                if (!File.Exists(path)) continue;
                string key = Path.GetFileNameWithoutExtension(path);
                if (byKey.ContainsKey(key)) continue;

                byKey[key] = new RecentAppEntry
                {
                    Name = GetFriendlyName(key, path),
                    ExecutablePath = path,
                    LastUsed = DateTime.Now.AddHours(-offset),
                    IsRunning = false,
                    Icon = ExtractIcon(path)
                };
                offset++;
            }
        }

        private static string ExpandKnownFolder(string rawPath)
        {
            foreach (KeyValuePair<string, string> pair in KnownFolderMap)
            {
                if (rawPath.StartsWith(pair.Key, StringComparison.OrdinalIgnoreCase))
                {
                    return pair.Value + rawPath.Substring(pair.Key.Length);
                }
            }
            return rawPath;
        }

        private static string GetFriendlyName(string fileKey, string exePath)
        {
            string mapped;
            if (FriendlyNames.TryGetValue(fileKey, out mapped))
            {
                return mapped;
            }

            try
            {
                FileVersionInfo info = FileVersionInfo.GetVersionInfo(exePath);
                if (!string.IsNullOrWhiteSpace(info.FileDescription) && info.FileDescription.Length <= 22)
                {
                    string desc = info.FileDescription.Trim();
                    if (desc.IndexOf("installer", StringComparison.OrdinalIgnoreCase) < 0 &&
                        desc.IndexOf("updater", StringComparison.OrdinalIgnoreCase) < 0)
                    {
                        desc = desc.Replace(" x64", "").Replace(" X64", "").Replace(" (x86)", "").Replace(" Classic", "").Trim();
                        return desc;
                    }
                }
            }
            catch
            {
            }

            string clean = fileKey.Replace(".Root", "").Replace(".root", "").Replace('_', ' ').Replace('-', ' ').Trim();
            clean = clean.Replace(" x64", "").Replace(" X64", "").Replace(" (x86)", "").Replace(" Classic", "").Trim();
            if (clean.Length > 0)
            {
                return char.ToUpperInvariant(clean[0]) + clean.Substring(1);
            }
            return fileKey;
        }

        private static ImageSource ExtractIcon(string exePath)
        {
            ImageSource cached;
            if (IconCache.TryGetValue(exePath, out cached))
            {
                return cached;
            }

            try
            {
                using (Icon ico = System.Drawing.Icon.ExtractAssociatedIcon(exePath))
                {
                    if (ico == null) return null;
                    BitmapSource source = Imaging.CreateBitmapSourceFromHIcon(
                        ico.Handle,
                        Int32Rect.Empty,
                        BitmapSizeOptions.FromEmptyOptions());
                    source.Freeze();
                    IconCache[exePath] = source;
                    return source;
                }
            }
            catch
            {
                return null;
            }
        }

        public static bool LaunchApp(string exePath)
        {
            try
            {
                if (string.IsNullOrEmpty(exePath) || !File.Exists(exePath))
                {
                    return false;
                }
                ProcessStartInfo psi = new ProcessStartInfo();
                psi.FileName = exePath;
                psi.UseShellExecute = true;
                Process.Start(psi);
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static string FormatRelativeTime(DateTime time)
        {
            TimeSpan span = DateTime.Now - time;
            if (span.TotalMinutes < 1) return "Just now";
            if (span.TotalMinutes < 60) return string.Format("{0}m ago", (int)span.TotalMinutes);
            if (span.TotalHours < 24) return string.Format("{0}h ago", (int)span.TotalHours);
            if (span.TotalDays < 7) return string.Format("{0}d ago", (int)span.TotalDays);
            return time.ToString("MMM d");
        }

        private static string Rot13(string input)
        {
            StringBuilder sb = new StringBuilder(input.Length);
            for (int i = 0; i < input.Length; i++)
            {
                char c = input[i];
                if (c >= 'a' && c <= 'z')
                    sb.Append((char)(((c - 'a' + 13) % 26) + 'a'));
                else if (c >= 'A' && c <= 'Z')
                    sb.Append((char)(((c - 'A' + 13) % 26) + 'A'));
                else
                    sb.Append(c);
            }
            return sb.ToString();
        }
    }
}
