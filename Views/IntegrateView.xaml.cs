using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator.Views
{
    public partial class IntegrateView : UserControl
    {
        public event Action<string> NavRequested;

        public IntegrateView()
        {
            InitializeComponent();
        }

        /// <summary>Pull the latest picks from the shared session and show them.</summary>
        public void Refresh()
        {
            var s = BuildSession.Current;

            lblMode.Text = "Mode: " + (s.IsoMode ? "ISO file" : "Offline image (WIM / ESD)");
            lblPath.Text = s.HasImage ? s.SourcePath : "(no source image picked \u2013 go to the Image page)";

            lstEditions.ItemsSource = s.HasEditions
                ? s.Editions.Select(ed => "Index " + ed.Index + ": " + ed.Name).ToList()
                : new List<string> { "(no editions ticked)" };

            int nOnline = s.OnlinePacks != null ? s.OnlinePacks.Count : 0;
            lblOnline.Text = "Online (Dell): " + nOnline + " pack(s)";
            lstOnline.ItemsSource = nOnline > 0 ? s.OnlinePacks.Select(p => "\u2022  " + p.Label).ToList() : new List<string>();

            int nLocal = s.LocalPaths != null ? s.LocalPaths.Count : 0;
            lblLocal.Text = "Local sources: " + nLocal;
            lstLocal.ItemsSource = nLocal > 0 ? s.LocalPaths.Select(p => "\u2022  " + p).ToList() : new List<string>();

            int nDebloat = (s.Debloat != null && s.Debloat.RemovePrefixes != null) ? s.Debloat.RemovePrefixes.Count : 0;
            lblDebloat.Text = (s.Debloat != null && s.Debloat.Enabled && nDebloat > 0)
                ? "Debloat: removing " + nDebloat + " app(s) (Settings page)"
                : "Debloat: off";

            // Output ISO only applies to ISO mode.
            rowOut.Visibility = s.IsoMode ? Visibility.Visible : Visibility.Collapsed;
            if (s.IsoMode && string.IsNullOrWhiteSpace(txtOut.Text))
                txtOut.Text = string.IsNullOrWhiteSpace(s.OutputIso) ? DeriveOutput(s) : s.OutputIso;

            if (string.IsNullOrWhiteSpace(txtWork.Text))
                txtWork.Text = string.IsNullOrWhiteSpace(s.WorkingFolder) ? DeriveWork(s) : s.WorkingFolder;

            // Reflect any in-flight or finished run (the live console lives on the Log page).
            if (BuildRun.IsRunning)
            {
                btnBuild.IsEnabled = false;
                btnBuild.Content = "Building\u2026 (see Log)";
                lblStatus.Text = string.IsNullOrEmpty(BuildRun.StatusText) ? "Building\u2026 watch the Log page." : BuildRun.StatusText;
            }
            else if (BuildRun.Current == BuildRun.Phase.Succeeded)
            {
                btnBuild.IsEnabled = false;
                btnBuild.Content = "Build Completed";
                lblStatus.Text = string.IsNullOrEmpty(BuildRun.StatusText) ? "Done. See the Log page." : BuildRun.StatusText;
            }
            else
            {
                btnBuild.IsEnabled = true;
                btnBuild.Content = "Start Build";
                lblStatus.Text = Validate(s);
            }
        }

        private static string DeriveOutput(BuildSession s)
        {
            try
            {
                string dir = !string.IsNullOrWhiteSpace(s.SourcePath) ? (Path.GetDirectoryName(s.SourcePath) ?? "") : "";
                string name = DetectWinVersion(s) + "-Build-" + DateTime.Now.ToString("ddMMyyyy-HHmmss") + ".iso";
                return string.IsNullOrEmpty(dir) ? name : Path.Combine(dir, name);
            }
            catch { return ""; }
        }

        private static string DetectWinVersion(BuildSession s)
        {
            string probe = (s.Editions != null && s.Editions.Count > 0) ? (s.Editions[0].Name ?? "") : "";
            if (probe.Length == 0) probe = s.SourcePath ?? "";
            probe = probe.ToLowerInvariant();
            if (probe.Contains("windows 10") || probe.Contains("windows_10") || probe.Contains("win10")) return "Windows_10";
            return "Windows_11";
        }

        private static string DeriveWork(BuildSession s)
        {
            try
            {
                string baseDir = !string.IsNullOrWhiteSpace(s.SourcePath)
                    ? (Path.GetDirectoryName(s.SourcePath) ?? Path.GetTempPath())
                    : Path.GetTempPath();
                return Path.Combine(baseDir, "WinIDI-Work");
            }
            catch { return Path.Combine(Path.GetTempPath(), "WinIDI-Work"); }
        }

        private static string Validate(BuildSession s)
        {
            var miss = new List<string>();
            if (!s.HasImage) miss.Add("a source image");
            if (!s.HasEditions) miss.Add("at least one edition");
            if (!s.HasDrivers) miss.Add("at least one driver source");
            return miss.Count == 0 ? "Ready to build." : "Still needed: " + string.Join(", ", miss) + ".";
        }

        private void btnBrowseOut_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Save the driver-injected ISO as",
                Filter = "ISO image (*.iso)|*.iso",
                FileName = string.IsNullOrWhiteSpace(txtOut.Text) ? "Windows-drivers.iso" : Path.GetFileName(txtOut.Text)
            };
            if (dlg.ShowDialog() == true) txtOut.Text = dlg.FileName;
        }

        private void btnBrowseWork_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Choose a working folder (needs lots of free space)" };
            if (!string.IsNullOrWhiteSpace(txtWork.Text) && Directory.Exists(txtWork.Text))
                dlg.InitialDirectory = txtWork.Text;
            if (dlg.ShowDialog() == true) txtWork.Text = dlg.FolderName;
        }

        private void btnBuild_Click(object sender, RoutedEventArgs e)
        {
            // If a build is already running, just hop to the Log page where Cancel lives.
            if (BuildRun.IsRunning) { var hh = NavRequested; if (hh != null) hh("log"); return; }

            var s = BuildSession.Current;
            string v = Validate(s);
            if (v != "Ready to build.") { lblStatus.Text = v; return; }

            s.OutputIso = txtOut.Text ?? "";
            s.WorkingFolder = txtWork.Text ?? "";

            bool iso = s.IsoMode;
            if (iso && string.IsNullOrWhiteSpace(s.OutputIso)) { lblStatus.Text = "Pick an output ISO path first."; return; }

            // Pre-flight: boot-image servicing needs the WinPE add-on for the ADK. Warn (don't hard-block)
            // before the build instead of surfacing a cryptic DISM error mid-way.
            if (iso && s.Provision != null && s.Provision.ServiceBootImage && ImageTools.FindWinPE() == null)
            {
                var go = MessageBox.Show(
                    "Boot-image servicing is enabled, but the Windows PE add-on for the ADK wasn't detected on this PC.\n\n" +
                    "Injecting storage drivers into boot.wim may fail without it. Install the WinPE add-on " +
                    "(Settings \u2192 Prerequisites \u2192 Open WinPE add-on page), matching your ADK version.\n\n" +
                    "Continue the build anyway? (The rest of the image is unaffected; only boot.wim servicing is at risk.)",
                    "Windows PE add-on not found", MessageBoxButton.YesNo, MessageBoxImage.Warning);
                if (go != MessageBoxResult.Yes) return;
            }

            string confirm = iso
                ? "This will download/extract drivers, mount the selected edition(s), inject drivers, and build:\n\n"
                    + s.OutputIso + "\n\nThis can take a while and use several GB. Continue?"
                : "This will inject drivers into the offline image:\n\n" + s.SourcePath + "\n\nContinue?";
            if (MessageBox.Show(confirm, "Start Build", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                return;

            s.Provision.MsixPackages = s.MsixPackages ?? new List<MsixPackage>();

            var o = new InjectionOptions
            {
                Target = iso ? TargetKind.Iso : TargetKind.OfflineWim,
                ImagePath = s.SourcePath,
                Editions = new List<WimImageInfo>(s.Editions),
                Packs = new List<DriverPack>(s.OnlinePacks ?? new List<DriverPack>()),
                LocalPaths = new List<string>(s.LocalPaths ?? new List<string>()),
                SourceOnline = s.OnlinePacks != null && s.OnlinePacks.Count > 0,
                OutputIso = iso ? s.OutputIso : "",
                CacheRoot = string.IsNullOrWhiteSpace(s.WorkingFolder) ? null : s.WorkingFolder,
                Provision = s.Provision,
                Debloat = s.Debloat,
                Force = false,
                Comment = ""
            };

            // Hand off to the shared controller and jump to the Log console.
            BuildRun.Start(o, iso);
            var h = NavRequested; if (h != null) h("log");
        }

        private void btnBack_Click(object sender, RoutedEventArgs e)
        {
            var h = NavRequested; if (h != null) h("drivers");
        }

        private void btnSaveTemplate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dlg = new SaveFileDialog
                {
                    Title = "Save build template",
                    Filter = "Build template (*.wibtemplate)|*.wibtemplate|JSON file (*.json)|*.json",
                    FileName = "build-" + DateTime.Now.ToString("yyyyMMdd-HHmm") + BuildTemplate.Extension,
                    AddExtension = true
                };
                if (dlg.ShowDialog() != true) return;
                BuildTemplate.Save(dlg.FileName);
                lblStatus.Text = "Template saved: " + dlg.FileName;
            }
            catch (Exception ex)
            {
                MessageBox.Show("Couldn't save the template:\n\n" + ex.Message, "Save template",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        private void btnLoadTemplate_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                var dlg = new OpenFileDialog
                {
                    Title = "Load build template",
                    Filter = "Build template (*.wibtemplate)|*.wibtemplate|JSON file (*.json)|*.json|All files (*.*)|*.*"
                };
                if (dlg.ShowDialog() != true) return;
                BuildTemplate.Load(dlg.FileName);
                var h = NavRequested; if (h != null) h("template-loaded");
            }
            catch (Exception ex)
            {
                MessageBox.Show("Couldn't load the template:\n\n" + ex.Message, "Load template",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }
    }
}
