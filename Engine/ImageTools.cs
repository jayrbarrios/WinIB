using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>One image (edition) inside a WIM/ESD.</summary>
    public sealed class WimImageInfo
    {
        public int Index { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";

        public override string ToString()
        {
            return "Index " + Index + ": " + Name;
        }
    }

    public static class ImageTools
    {
        private static readonly Regex IndexRx = new Regex("^Index\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase);
        private static readonly Regex NameRx = new Regex("^Name\\s*:\\s*(.+)$", RegexOptions.IgnoreCase);
        private static readonly Regex DescRx = new Regex("^Description\\s*:\\s*(.+)$", RegexOptions.IgnoreCase);

        /// <summary>Run a process to completion, capturing combined stdout+stderr.</summary>
        public static int Run(string exe, string args, out string output)
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            var sb = new StringBuilder();
            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (e.Data != null) sb.AppendLine(e.Data); };
                p.ErrorDataReceived += (s, e) => { if (e.Data != null) sb.AppendLine(e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                output = sb.ToString();
                return p.ExitCode;
            }
        }

        /// <summary>Enumerate the editions inside a WIM/ESD via DISM.</summary>
        public static List<WimImageInfo> GetWimEditions(string wimOrEsdPath)
        {
            string outp;
            int rc = Run("dism.exe", "/English /Get-WimInfo /WimFile:\"" + wimOrEsdPath + "\"", out outp);
            if (rc != 0) throw new Exception("dism /Get-WimInfo failed (exit " + rc + "):\r\n" + outp);
            return ParseWimInfo(outp);
        }

        private static List<WimImageInfo> ParseWimInfo(string text)
        {
            var list = new List<WimImageInfo>();
            WimImageInfo cur = null;
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                var mi = IndexRx.Match(line);
                if (mi.Success)
                {
                    cur = new WimImageInfo { Index = int.Parse(mi.Groups[1].Value) };
                    list.Add(cur);
                    continue;
                }
                if (cur == null) continue;
                var mn = NameRx.Match(line);
                if (mn.Success) { cur.Name = mn.Groups[1].Value.Trim(); continue; }
                var md = DescRx.Match(line);
                if (md.Success) cur.Description = md.Groups[1].Value.Trim();
            }
            return list;
        }

        private static string PsEscape(string s)
        {
            return (s ?? "").Replace("'", "''");
        }

        /// <summary>Mount an ISO and return its drive letter (e.g. "E").</summary>
        public static string MountIso(string isoPath)
        {
            string ps = "$ErrorActionPreference='Stop'; " +
                        "$v = Mount-DiskImage -ImagePath '" + PsEscape(isoPath) + "' -PassThru | Get-Volume; " +
                        "Write-Output $v.DriveLetter";
            string outp;
            int rc = Run("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", out outp);
            if (rc != 0) throw new Exception("Mounting the ISO failed:\r\n" + outp);

            string letter = outp
                .Replace("\r", "")
                .Split('\n')
                .Select(x => x.Trim())
                .LastOrDefault(x => x.Length == 1 && char.IsLetter(x[0]));

            if (string.IsNullOrEmpty(letter))
                throw new Exception("Could not determine the ISO drive letter. Output:\r\n" + outp);
            return letter;
        }

        public static void DismountIso(string isoPath)
        {
            string ps = "Dismount-DiskImage -ImagePath '" + PsEscape(isoPath) + "' | Out-Null";
            string outp;
            Run("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"", out outp);
        }

        /// <summary>Enumerate editions inside an ISO's install.wim/esd (mounts, reads, dismounts).</summary>
        public static List<WimImageInfo> GetIsoEditions(string isoPath)
        {
            string letter = MountIso(isoPath);
            try
            {
                string wim = letter + ":\\sources\\install.wim";
                string esd = letter + ":\\sources\\install.esd";
                string src = File.Exists(wim) ? wim : (File.Exists(esd) ? esd : null);
                if (src == null)
                    throw new Exception("This ISO has no \\sources\\install.wim or install.esd.");
                return GetWimEditions(src);
            }
            finally
            {
                DismountIso(isoPath);
            }
        }

        /// <summary>Locate oscdimg.exe (Windows ADK Deployment Tools). Returns null if not found.</summary>
        public static string FindOscdimg()
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            };
            foreach (var r in roots)
            {
                if (string.IsNullOrEmpty(r)) continue;
                string baseDir = Path.Combine(r, "Windows Kits", "10", "Assessment and Deployment Kit", "Deployment Tools");
                if (!Directory.Exists(baseDir)) continue;
                try
                {
                    var hit = Directory.EnumerateFiles(baseDir, "oscdimg.exe", SearchOption.AllDirectories).FirstOrDefault();
                    if (hit != null) return hit;
                }
                catch { }
            }

            // Fall back to a PATH probe ("where oscdimg.exe").
            try
            {
                string outp;
                int rc = Run("where", "oscdimg.exe", out outp);
                if (rc == 0)
                {
                    var first = outp.Replace("\r", "").Split('\n')
                        .Select(x => x.Trim())
                        .FirstOrDefault(x => x.Length > 0 && File.Exists(x));
                    if (first != null) return first;
                }
            }
            catch { }

            return null;
        }

        /// <summary>Locate the Windows PE add-on for the ADK (a separate download from the Deployment
        /// Tools). Returns the "Windows Preinstallation Environment" folder, or null if not installed.
        /// Needed to service boot.wim (storage-driver injection) without WinPE-OC dependency errors.</summary>
        public static string FindWinPE()
        {
            var roots = new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles)
            };
            foreach (var r in roots)
            {
                if (string.IsNullOrEmpty(r)) continue;
                string baseDir = Path.Combine(r, "Windows Kits", "10", "Assessment and Deployment Kit",
                    "Windows Preinstallation Environment");
                if (!Directory.Exists(baseDir)) continue;
                // The add-on ships the amd64 WinPE optional components + a baseline winpe.wim; either marks it present.
                string ocs = Path.Combine(baseDir, "amd64", "WinPE_OCs");
                string wim = Path.Combine(baseDir, "amd64", "en-us", "winpe.wim");
                if (Directory.Exists(ocs) || File.Exists(wim)) return baseDir;
                try
                {
                    if (Directory.EnumerateFiles(baseDir, "winpe.wim", SearchOption.AllDirectories).Any())
                        return baseDir;
                }
                catch { }
            }
            return null;
        }
    }
}
