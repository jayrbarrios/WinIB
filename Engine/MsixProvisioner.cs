using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace WinImageDriverIntegrator.Engine
{
    /// <summary>
    /// Provisions MSIX / AppX packages into a mounted offline image using
    /// DISM /Add-ProvisionedAppxPackage. Runs during the same offline servicing
    /// window as Debloat (after mount, before commit/unmount). Each package is
    /// fault-isolated: a failure logs and continues so one bad package never
    /// aborts the whole build.
    /// </summary>
    public static class MsixProvisioner
    {
        /// <summary>Hard cap on packages per image (UI enforces this too).</summary>
        public const int MaxPackages = 10;

        public static void Apply(string mountDir, IList<MsixPackage> packages, IProgress<string> log)
        {
            if (packages == null || packages.Count == 0)
            {
                log?.Report("[MSIX] No packages selected; skipping.");
                return;
            }

            int total = Math.Min(packages.Count, MaxPackages);
            log?.Report($"[MSIX] Provisioning {total} package(s) into the image. "
                      + "Note: each package increases image size and the apply time on the target laptop.");

            for (int i = 0; i < total; i++)
            {
                MsixPackage pkg = packages[i];
                int n = i + 1;
                try
                {
                    if (pkg == null || string.IsNullOrWhiteSpace(pkg.PackagePath) || !File.Exists(pkg.PackagePath))
                    {
                        log?.Report($"[MSIX {n}/{total}] SKIP — file not found: {pkg?.PackagePath}");
                        continue;
                    }

                    string args = BuildArgs(mountDir, pkg);
                    log?.Report($"[MSIX {n}/{total}] Provisioning {pkg.DisplayName} ...");
                    int rc = RunDism(args, log);

                    if (rc == 0)
                        log?.Report($"[MSIX {n}/{total}] OK — {pkg.DisplayName}");
                    else
                        log?.Report($"[MSIX {n}/{total}] FAILED (DISM exit 0x{rc:X8}) — {pkg.DisplayName}. "
                                  + "Common cause: missing framework dependency (0x80073CF3) or untrusted signature. "
                                  + "Continuing with remaining packages.");
                }
                catch (Exception ex)
                {
                    log?.Report($"[MSIX {n}/{total}] ERROR — {ex.Message}. Continuing with remaining packages.");
                }
            }

            log?.Report("[MSIX] Done.");
        }

        private static string BuildArgs(string mountDir, MsixPackage pkg)
        {
            var sb = new StringBuilder();
            sb.Append("/Image:\"").Append(mountDir).Append("\" /Add-ProvisionedAppxPackage");
            sb.Append(" /PackagePath:\"").Append(pkg.PackagePath).Append("\"");

            if (pkg.Dependencies != null)
            {
                foreach (string dep in pkg.Dependencies)
                {
                    if (!string.IsNullOrWhiteSpace(dep) && File.Exists(dep))
                        sb.Append(" /DependencyPackagePath:\"").Append(dep).Append("\"");
                }
            }

            if (!pkg.SkipLicense && !string.IsNullOrWhiteSpace(pkg.LicensePath) && File.Exists(pkg.LicensePath))
                sb.Append(" /LicensePath:\"").Append(pkg.LicensePath).Append("\"");
            else
                sb.Append(" /SkipLicense");

            // Provision for every region so the app lands for all users regardless of locale.
            sb.Append(" /Region:all");
            return sb.ToString();
        }

        private static int RunDism(string args, IProgress<string> log)
        {
            var psi = new ProcessStartInfo("dism.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

            using (var p = new Process { StartInfo = psi })
            {
                p.OutputDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) log?.Report("    " + e.Data); };
                p.ErrorDataReceived += (s, e) => { if (!string.IsNullOrEmpty(e.Data)) log?.Report("    " + e.Data); };
                p.Start();
                p.BeginOutputReadLine();
                p.BeginErrorReadLine();
                p.WaitForExit();
                return p.ExitCode;
            }
        }
    }
}
