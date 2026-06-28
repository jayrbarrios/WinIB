using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator.Views
{
    public partial class SettingsView : UserControl
    {
        public event Action<string> NavRequested;
        private void Raise(string key) { var h = NavRequested; if (h != null) h(key); }
        private void btnBack_Click(object sender, RoutedEventArgs e) { Raise("drivers"); }
        private void btnNext_Click(object sender, RoutedEventArgs e) { Raise("integrate"); }

        private sealed class AppItem
        {
            public string Label;
            public string Prefix;   // DisplayName/PackageName prefix to match
            public bool Default;
            public CheckBox Box;
        }
        private sealed class AppGroup
        {
            public string Title;
            public List<AppItem> Items = new List<AppItem>();
        }

        private readonly List<AppGroup> _groups = new List<AppGroup>();

        // ---- Files / Scripts tab ----
        private const int MaxBootEntries = 10;

        // One editable path row (a .ps1 script, or a file/folder payload). Order is the 1-based run/list
        // position shown in the UI; it updates when rows are added, removed or reordered.
        private sealed class PathRow : INotifyPropertyChanged
        {
            private int _order;
            private string _path = "";
            public int Order
            {
                get { return _order; }
                set { _order = value; OnChanged("Order"); OnChanged("OrderLabel"); }
            }
            public string Path
            {
                get { return _path; }
                set { _path = value; OnChanged("Path"); }
            }
            public string OrderLabel { get { return _order.ToString("00"); } }
            public event PropertyChangedEventHandler PropertyChanged;
            private void OnChanged(string n)
            {
                var h = PropertyChanged;
                if (h != null) h(this, new PropertyChangedEventArgs(n));
            }
        }

        private readonly ObservableCollection<PathRow> _scripts = new ObservableCollection<PathRow>();
        private readonly ObservableCollection<PathRow> _files = new ObservableCollection<PathRow>();

        public SettingsView()
        {
            InitializeComponent();
            BuildCatalog();
            BuildUi();
            SetListEnabled(false); // debloat off by default (opt-in)
            UpdateCount();
            foreach (var p in BuildSession.Current.MsixPackages) MsixAddOn.Packages.Add(p);
            lstScripts.ItemsSource = _scripts;
            lstFiles.ItemsSource = _files;
            LoadProvisioning();
            LoadDebloat();
            _ = RefreshPrereqsAsync();
        }

        // Restore the debloat selection from a loaded template. Leaves the built-in defaults alone for
        // a fresh session (nothing configured yet) so first-run behaviour is unchanged.
        private void LoadDebloat()
        {
            var d = BuildSession.Current != null ? BuildSession.Current.Debloat : null;
            if (d == null) return;
            bool hasConfig = d.Enabled || d.BlockConsumerApps || (d.RemovePrefixes != null && d.RemovePrefixes.Count > 0);
            if (!hasConfig) return;

            chkEnable.IsChecked = d.Enabled;
            if (chkBlockConsumer != null) chkBlockConsumer.IsChecked = d.BlockConsumerApps;
            var set = new HashSet<string>(d.RemovePrefixes ?? new List<string>(), StringComparer.OrdinalIgnoreCase);
            foreach (var g in _groups)
                foreach (var it in g.Items)
                    if (it.Box != null) it.Box.IsChecked = set.Contains(it.Prefix);

            SetListEnabled(chkEnable.IsChecked == true);
            UpdateCount();
        }

        private void BuildCatalog()
        {
            _groups.Add(Group("Gaming & Xbox",
                I("Xbox Game Bar", "Microsoft.XboxGamingOverlay", true),
                I("Xbox Game Bar overlay", "Microsoft.XboxGameOverlay", true),
                I("Xbox speech-to-text", "Microsoft.XboxSpeechToTextOverlay", true),
                I("Xbox Console Companion", "Microsoft.XboxApp", true),
                I("Xbox app (Game Bar host)", "Microsoft.GamingApp", true)));

            _groups.Add(Group("Media",
                I("Groove Music / Media Player", "Microsoft.ZuneMusic", true),
                I("Movies & TV", "Microsoft.ZuneVideo", true)));

            _groups.Add(Group("Consumer & sponsored apps",
                I("Candy Crush Saga", "king.com.CandyCrushSaga", true),
                I("Candy Crush Soda Saga", "king.com.CandyCrushSodaSaga", true),
                I("Solitaire Collection", "Microsoft.MicrosoftSolitaireCollection", true),
                I("Spotify", "SpotifyAB.SpotifyMusic", true),
                I("Disney+", "Disney.", true),
                I("TikTok", "BytedancePte.TikTok", true),
                I("Instagram / Facebook (sponsored)", "Facebook.", true),
                I("Clipchamp (video editor)", "Clipchamp.Clipchamp", true)));

            _groups.Add(Group("Communication",
                I("Microsoft Teams (consumer chat)", "MicrosoftTeams", true),
                I("Skype", "Microsoft.SkypeApp", true),
                I("People", "Microsoft.People", true)));

            _groups.Add(Group("Utilities & gadgets",
                I("Weather", "Microsoft.BingWeather", true),
                I("News", "Microsoft.BingNews", true),
                I("Feedback Hub", "Microsoft.WindowsFeedbackHub", true),
                I("Get Help", "Microsoft.GetHelp", true),
                I("Tips / Get Started", "Microsoft.Getstarted", true)));

            _groups.Add(Group("Assistants (compliance)",
                I("Cortana", "Microsoft.549981C3F5F10", true),
                I("Copilot", "Microsoft.Copilot", false)));
        }

        private static AppGroup Group(string title, params AppItem[] items)
        {
            var g = new AppGroup { Title = title };
            g.Items.AddRange(items);
            return g;
        }
        private static AppItem I(string label, string prefix, bool def)
        {
            return new AppItem { Label = label, Prefix = prefix, Default = def };
        }

        private void BuildUi()
        {
            foreach (var g in _groups)
            {
                var header = new TextBlock { Text = g.Title.ToUpperInvariant() };
                var st = TryFindResource("FieldLabel") as Style;
                if (st != null) header.Style = st;
                header.Margin = new Thickness(0, 10, 0, 4);
                panelApps.Children.Add(header);

                foreach (var it in g.Items)
                {
                    var cb = new CheckBox
                    {
                        Content = it.Label,
                        IsChecked = it.Default,
                        Margin = new Thickness(2, 4, 0, 4),
                        FontSize = 13
                    };
                    cb.SetResourceReference(Control.ForegroundProperty, "InkBrush"); // theme-aware, like the Provisioning tab
                    cb.Checked += (s, e) => UpdateCount();
                    cb.Unchecked += (s, e) => UpdateCount();
                    it.Box = cb;
                    panelApps.Children.Add(cb);
                }
            }
        }

        private void SetListEnabled(bool on)
        {
            panelApps.IsEnabled = on;
            btnRecommended.IsEnabled = on;
            btnAll.IsEnabled = on;
            btnNone.IsEnabled = on;
        }

        private void UpdateCount()
        {
            int n = 0;
            foreach (var g in _groups) foreach (var it in g.Items) if (it.Box != null && it.Box.IsChecked == true) n++;
            lblCount.Text = chkEnable.IsChecked == true
                ? n + " app(s) selected for removal."
                : "Debloat is off \u2013 the image is left as-is.";
        }

        private void chkEnable_Toggled(object sender, RoutedEventArgs e)
        {
            SetListEnabled(chkEnable.IsChecked == true);
            UpdateCount();
        }

        private void btnRecommended_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _groups) foreach (var it in g.Items) if (it.Box != null) it.Box.IsChecked = it.Default;
        }
        private void btnAll_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _groups) foreach (var it in g.Items) if (it.Box != null) it.Box.IsChecked = true;
        }
        private void btnNone_Click(object sender, RoutedEventArgs e)
        {
            foreach (var g in _groups) foreach (var it in g.Items) if (it.Box != null) it.Box.IsChecked = false;
        }

        public void CommitToSession()
        {
            var d = BuildSession.Current.Debloat;
            d.Enabled = chkEnable.IsChecked == true;
            d.BlockConsumerApps = chkBlockConsumer != null && chkBlockConsumer.IsChecked == true;
            d.RemovePrefixes = new List<string>();
            foreach (var g in _groups)
                foreach (var it in g.Items)
                    if (it.Box != null && it.Box.IsChecked == true) d.RemovePrefixes.Add(it.Prefix);

            BuildSession.Current.MsixPackages = MsixAddOn.Packages.ToList();
            CommitProvisioning();
        }

        // ---- Provisioning tab ----
        private void LoadProvisioning()
        {
            var p = BuildSession.Current.Provision;
            chkProvEnable.IsChecked  = p.Enabled;
            chkCreateAdmin.IsChecked = p.CreateAdmin;
            txtAdminUser.Text        = p.AdminUser ?? "DemoAdmin";
            chkBlankPwd.IsChecked    = p.BlankPassword;
            chkBypassOobe.IsChecked  = p.BypassOobe;
            chkAutoLogon.IsChecked   = p.AutoLogon;
            txtLocale.Text           = p.Locale ?? "";
            txtKeyboard.Text         = p.Keyboard ?? "";
            txtWallpaper.Text        = p.WallpaperPath ?? "";
            txtBgInfo.Text           = p.BgInfoSourceDir ?? "";
            txtWifiProfile.Text      = p.WifiProfilePath ?? "";
            txtWifiScript.Text       = p.WifiScriptPath ?? "";
            chkOffice.IsChecked      = p.OfficeInstall;
            SelectByTag(cmbOfficeProduct, p.OfficeProductId);
            SelectByTag(cmbOfficeChannel, p.OfficeChannel);
            SelectByTag(cmbOfficeArch, p.OfficeEdition);
            SelectByTag(cmbPartition, string.IsNullOrEmpty(p.PartitionLayout) ? "default" : p.PartitionLayout);
            if (txtProductKey != null) txtProductKey.Text = p.ProductKey ?? "";
            provBody.IsEnabled  = p.Enabled;
            adminBody.IsEnabled = p.CreateAdmin;
            officeBody.IsEnabled = p.OfficeInstall;
            chkWindowsUpdate.IsChecked = p.WindowsUpdate;
            rbWuAuto.IsChecked = p.WindowsUpdateAuto;
            rbWuManual.IsChecked = !p.WindowsUpdateAuto;
            txtWuDir.Text = p.WindowsUpdateDir ?? "";
            wuBody.IsEnabled = p.WindowsUpdate;
            wuManualBody.IsEnabled = !p.WindowsUpdateAuto;
            if (chkNetFx3 != null) chkNetFx3.IsChecked = p.EnableNetFx3;
            if (chkVcRedist != null) chkVcRedist.IsChecked = p.IncludeVcRedist;
            if (chkVcRedistArm64 != null)
            {
                chkVcRedistArm64.IsChecked = p.VcRedistArm64;
                chkVcRedistArm64.IsEnabled = p.IncludeVcRedist;
            }

            _scripts.Clear();
            if (p.BootScripts != null)
                foreach (string s in p.BootScripts)
                    if (!string.IsNullOrWhiteSpace(s)) _scripts.Add(new PathRow { Path = s });
            Renumber(_scripts);

            _files.Clear();
            if (p.BootFiles != null)
                foreach (string f in p.BootFiles)
                    if (!string.IsNullOrWhiteSpace(f)) _files.Add(new PathRow { Path = f });
            Renumber(_files);
        }

        private void CommitProvisioning()
        {
            var p = BuildSession.Current.Provision;
            p.Enabled         = chkProvEnable.IsChecked == true;
            p.CreateAdmin     = chkCreateAdmin.IsChecked == true;
            p.AdminUser       = string.IsNullOrWhiteSpace(txtAdminUser.Text) ? "DemoAdmin" : txtAdminUser.Text.Trim();
            p.BlankPassword   = chkBlankPwd.IsChecked == true;
            p.BypassOobe      = chkBypassOobe.IsChecked == true;
            p.AutoLogon       = chkAutoLogon.IsChecked == true;
            p.Locale          = (txtLocale.Text ?? "").Trim();
            p.Keyboard        = (txtKeyboard.Text ?? "").Trim();
            p.WallpaperPath   = (txtWallpaper.Text ?? "").Trim();
            p.BgInfoSourceDir = (txtBgInfo.Text ?? "").Trim();
            p.WifiProfilePath = (txtWifiProfile.Text ?? "").Trim();
            p.WifiScriptPath  = (txtWifiScript.Text ?? "").Trim();
            p.OfficeInstall   = chkOffice.IsChecked == true;
            p.OfficeProductId = TagOf(cmbOfficeProduct, "O365ProPlusRetail");
            p.OfficeChannel   = TagOf(cmbOfficeChannel, "Current");
            p.OfficeEdition   = TagOf(cmbOfficeArch, "64");
            p.PartitionLayout = TagOf(cmbPartition, "default");
            p.ProductKey = (txtProductKey != null ? (txtProductKey.Text ?? "") : "").Trim();
            p.WindowsUpdate    = chkWindowsUpdate.IsChecked == true;
            p.WindowsUpdateAuto = rbWuAuto.IsChecked == true;
            p.WindowsUpdateDir = (txtWuDir.Text ?? "").Trim();
            p.EnableNetFx3 = chkNetFx3 != null && chkNetFx3.IsChecked == true;
            p.IncludeVcRedist = chkVcRedist != null && chkVcRedist.IsChecked == true;
            p.VcRedistArm64 = chkVcRedistArm64 != null && chkVcRedistArm64.IsChecked == true;

            p.BootScripts = _scripts
                .Select(r => (r.Path ?? "").Trim()).Where(s => s.Length > 0).Take(MaxBootEntries).ToList();
            p.BootFiles = _files
                .Select(r => (r.Path ?? "").Trim()).Where(s => s.Length > 0).Take(MaxBootEntries).ToList();
        }

        // ---- Files / Scripts handlers ----
        private static void Renumber(ObservableCollection<PathRow> col)
        {
            for (int i = 0; i < col.Count; i++) col[i].Order = i + 1;
        }

        private static PathRow RowOf(object sender)
        {
            var fe = sender as FrameworkElement;
            return fe != null ? fe.DataContext as PathRow : null;
        }

        private static void CapReached(string what)
        {
            MessageBox.Show("You can add up to " + MaxBootEntries + " " + what + ".",
                "Window Image Builder", MessageBoxButton.OK, MessageBoxImage.Information);
        }

        private void btnAddScript_Click(object sender, RoutedEventArgs e)
        {
            if (_scripts.Count >= MaxBootEntries) { CapReached("scripts"); return; }
            var dlg = new OpenFileDialog
            {
                Title = "Select first-boot script(s)",
                Filter = "PowerShell script (*.ps1)|*.ps1|All files|*.*",
                CheckFileExists = true,
                Multiselect = true
            };
            if (dlg.ShowDialog() == true)
            {
                foreach (string f in dlg.FileNames)
                {
                    if (_scripts.Count >= MaxBootEntries) break;
                    _scripts.Add(new PathRow { Path = f });
                }
                Renumber(_scripts);
            }
        }

        private void btnBrowseScriptRow_Click(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null) return;
            var dlg = new OpenFileDialog
            {
                Title = "Select first-boot script",
                Filter = "PowerShell script (*.ps1)|*.ps1|All files|*.*",
                CheckFileExists = true
            };
            if (dlg.ShowDialog() == true) row.Path = dlg.FileName;
        }

        private void btnRemoveScriptRow_Click(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null) return;
            _scripts.Remove(row);
            Renumber(_scripts);
        }

        private void btnAddFile_Click(object sender, RoutedEventArgs e)
        {
            if (_files.Count >= MaxBootEntries) { CapReached("file/folder entries"); return; }
            var dlg = new OpenFileDialog
            {
                Title = "Select file(s) to ship to the image",
                Filter = "All files|*.*",
                CheckFileExists = true,
                Multiselect = true
            };
            if (dlg.ShowDialog() == true)
            {
                foreach (string f in dlg.FileNames)
                {
                    if (_files.Count >= MaxBootEntries) break;
                    _files.Add(new PathRow { Path = f });
                }
                Renumber(_files);
            }
        }

        private void btnAddFolder_Click(object sender, RoutedEventArgs e)
        {
            if (_files.Count >= MaxBootEntries) { CapReached("file/folder entries"); return; }
            var dlg = new OpenFolderDialog { Title = "Select a folder to ship to the image" };
            if (dlg.ShowDialog() == true)
            {
                _files.Add(new PathRow { Path = dlg.FolderName });
                Renumber(_files);
            }
        }

        private void btnFileRowFile_Click(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null) return;
            var dlg = new OpenFileDialog { Title = "Select file", Filter = "All files|*.*", CheckFileExists = true };
            if (dlg.ShowDialog() == true) row.Path = dlg.FileName;
        }

        private void btnFileRowFolder_Click(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null) return;
            var dlg = new OpenFolderDialog { Title = "Select folder" };
            if (dlg.ShowDialog() == true) row.Path = dlg.FolderName;
        }

        private void btnRemoveFileRow_Click(object sender, RoutedEventArgs e)
        {
            var row = RowOf(sender);
            if (row == null) return;
            _files.Remove(row);
            Renumber(_files);
        }

        private void chkProvEnable_Toggled(object sender, RoutedEventArgs e)
        {
            if (provBody != null) provBody.IsEnabled = chkProvEnable.IsChecked == true;
        }

        private void chkVcRedist_Toggled(object sender, RoutedEventArgs e)
        {
            if (chkVcRedistArm64 != null) chkVcRedistArm64.IsEnabled = chkVcRedist.IsChecked == true;
        }

        private void chkCreateAdmin_Toggled(object sender, RoutedEventArgs e)
        {
            if (adminBody != null) adminBody.IsEnabled = chkCreateAdmin.IsChecked == true;
        }

        private void btnBrowseWallpaper_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "Select wallpaper",
                Filter = "JPEG images|*.jpg;*.jpeg|All files|*.*", CheckFileExists = true };
            if (dlg.ShowDialog() == true) txtWallpaper.Text = dlg.FileName;
        }

        private void btnBrowseBgInfo_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Select BGInfo source folder" };
            if (dlg.ShowDialog() == true) txtBgInfo.Text = dlg.FolderName;
        }

        private void btnBrowseWifiProfile_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "Select Wi-Fi profile",
                Filter = "Wi-Fi profile (*.xml)|*.xml|All files|*.*", CheckFileExists = true };
            if (dlg.ShowDialog() == true) txtWifiProfile.Text = dlg.FileName;
        }

        private void btnBrowseWifiScript_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog { Title = "Select Wi-Fi config script",
                Filter = "PowerShell script (*.ps1)|*.ps1|All files|*.*", CheckFileExists = true };
            if (dlg.ShowDialog() == true) txtWifiScript.Text = dlg.FileName;
        }

        private void chkOffice_Toggled(object sender, RoutedEventArgs e)
        {
            if (officeBody != null) officeBody.IsEnabled = chkOffice.IsChecked == true;
        }

        private void chkWindowsUpdate_Toggled(object sender, RoutedEventArgs e)
        {
            if (wuBody != null) wuBody.IsEnabled = chkWindowsUpdate.IsChecked == true;
        }

        private void rbWuMode_Changed(object sender, RoutedEventArgs e)
        {
            if (wuManualBody != null && rbWuManual != null)
                wuManualBody.IsEnabled = rbWuManual.IsChecked == true;
        }

        private void btnBrowseWu_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Select the Windows update package folder (.msu / .cab)" };
            if (dlg.ShowDialog() == true) txtWuDir.Text = dlg.FolderName;
        }

        // Clear an optional path box. The button's Tag points at the TextBox to empty.
        private void btnClearPath_Click(object sender, RoutedEventArgs e)
        {
            var b = sender as Button;
            var tb = b != null ? b.Tag as TextBox : null;
            if (tb != null) tb.Clear();
        }

        private void cmbPartition_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (lblPartitionWarn == null) return;
            bool wipe = TagOf(cmbPartition, "default") != "default";
            lblPartitionWarn.Foreground = wipe
                ? new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0xC0, 0x39, 0x2B))
                : new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x6B, 0x72, 0x80));
        }

        // Force the product key to upper case. CharacterCasing="Upper" handles typed input (no caret jump);
        // this catches PASTED text, which WPF's CharacterCasing does not convert.
        private void txtProductKey_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (txtProductKey == null) return;
            string cur = txtProductKey.Text ?? "";
            string up = cur.ToUpperInvariant();
            if (up != cur)
            {
                int caret = txtProductKey.CaretIndex;
                txtProductKey.Text = up;                       // re-enters TextChanged once; then up == cur, no-op
                txtProductKey.CaretIndex = System.Math.Min(caret, txtProductKey.Text.Length);
            }
        }

        private static string TagOf(ComboBox cb, string fallback)
        {
            var it = cb.SelectedItem as ComboBoxItem;
            var t = it != null ? it.Tag as string : null;
            return string.IsNullOrEmpty(t) ? fallback : t;
        }

        private static void SelectByTag(ComboBox cb, string tag)
        {
            foreach (var o in cb.Items)
            {
                var it = o as ComboBoxItem;
                if (it != null && (it.Tag as string) == tag) { cb.SelectedItem = it; return; }
            }
            if (cb.Items.Count > 0) cb.SelectedIndex = 0;
        }

        // ---- Prerequisites tab ----
        // adksetup is an online stub. linkid=2289980 = Windows ADK 10.1.26100.2454 (Dec 2024),
        // which covers Windows 11 25H2/24H2 + x64. The Nov 2025 ADK (linkid=2337875) is 26H1 Arm64.
        // Confirm the current link per release at https://aka.ms/adk
        private const string AdkSetupUrl = "https://go.microsoft.com/fwlink/?linkid=2289980";
        private const string AdkPageUrl  = "https://learn.microsoft.com/en-us/windows-hardware/get-started/adk-install";

        private async Task RefreshPrereqsAsync()
        {
            string oscdimg = null;
            try { oscdimg = ImageTools.FindOscdimg(); } catch { }
            bool adk = !string.IsNullOrEmpty(oscdimg);
            SetDot(lblAdkDot, adk);
            lblAdkStatus.Text = adk ? ("Found: " + oscdimg)
                                    : "Not found \u2013 required to write bootable ISOs.";

            // WinPE add-on is OPTIONAL - only needed when servicing boot.wim (storage-driver injection).
            // Show amber (not red) when missing so it doesn't read as a blocking error.
            string winpe = null;
            try { winpe = ImageTools.FindWinPE(); } catch { }
            bool hasWinpe = !string.IsNullOrEmpty(winpe);
            if (hasWinpe)
            {
                SetDot(lblWinpeDot, true);
                lblWinpeStatus.Text = "Found: " + winpe;
            }
            else
            {
                lblWinpeDot.Foreground = new SolidColorBrush(Color.FromRgb(0xCA, 0x8A, 0x04)); // amber - optional
                lblWinpeStatus.Text = "Not installed \u2013 only needed if you tick \u201cinject storage drivers into the boot image\u201d (RAID / Intel VMD). Install the WinPE add-on for the same ADK version.";
            }

            bool online = await IsOnlineAsync();
            SetDot(lblNetDot, online);
            lblNetStatus.Text = online ? "Connected." : "Offline \u2013 connect to download the ADK.";

            CheckWorkingDrive();

            btnInstallAdk.IsEnabled = !adk && online;
            if (adk)          lblAdkHint.Text = "All set \u2013 the Deployment Tools are installed.";
            else if (!online) lblAdkHint.Text = "You're offline. Connect to the internet, then Re-check to enable the download.";
            else              lblAdkHint.Text = "Installs the minimum ADK feature only (OptionId.DeploymentTools). Requires administrator approval.";
        }

        private void SetDot(TextBlock dot, bool ok)
        {
            dot.Foreground = new SolidColorBrush(ok ? Color.FromRgb(0x16, 0xA3, 0x4A)   // green
                                                    : Color.FromRgb(0xD9, 0x53, 0x4F)); // red
        }

        private const long RequiredFreeBytes = 300L * 1024 * 1024 * 1024; // 300 GB

        // Check free space on the drive that will host the working folder (mount, driver staging,
        // ISO assembly). Uses the chosen working folder if set, otherwise the default temp location.
        private void CheckWorkingDrive()
        {
            try
            {
                string work = BuildSession.Current != null ? BuildSession.Current.WorkingFolder : null;
                if (string.IsNullOrWhiteSpace(work)) work = Path.GetTempPath();
                string root = Path.GetPathRoot(Path.GetFullPath(work));

                var di = new DriveInfo(root);
                long free = di.AvailableFreeSpace;
                long total = di.TotalSize;
                bool ok = free >= RequiredFreeBytes;

                SetDot(lblDiskDot, ok);
                lblDiskStatus.Text = root + "  \u2013  " + Gb(free) + " free of " + Gb(total) +
                    (ok ? "." : "  (under the 300 GB recommended for mounting + ISO staging).");
            }
            catch (Exception ex)
            {
                SetDot(lblDiskDot, false);
                lblDiskStatus.Text = "Couldn't read the working drive: " + ex.Message;
            }
        }

        private static string Gb(long bytes)
        {
            return (bytes / 1024.0 / 1024.0 / 1024.0).ToString("0") + " GB";
        }

        private static async Task<bool> IsOnlineAsync()
        {
            if (!NetworkInterface.GetIsNetworkAvailable()) return false;
            try
            {
                using (var c = new HttpClient { Timeout = TimeSpan.FromSeconds(4) })
                using (var req = new HttpRequestMessage(HttpMethod.Head, "https://www.microsoft.com"))
                using (var resp = await c.SendAsync(req))
                    return (int)resp.StatusCode < 500;
            }
            catch { return false; }
        }

        private void btnRecheck_Click(object sender, RoutedEventArgs e) { _ = RefreshPrereqsAsync(); }

        private void btnAdkPage_Click(object sender, RoutedEventArgs e)
        {
            try { Process.Start(new ProcessStartInfo(AdkPageUrl) { UseShellExecute = true }); } catch { }
        }

        private void btnWinpePage_Click(object sender, RoutedEventArgs e)
        {
            // The ADK install page hosts the "Windows PE add-on for the Windows ADK" download.
            try { Process.Start(new ProcessStartInfo(AdkPageUrl) { UseShellExecute = true }); } catch { }
        }

        private async void btnInstallAdk_Click(object sender, RoutedEventArgs e)
        {
            if (!await IsOnlineAsync())
            {
                MessageBox.Show("No internet connection detected. Connect, then try again.",
                    "Window Image Builder", MessageBoxButton.OK, MessageBoxImage.Warning);
                _ = RefreshPrereqsAsync();
                return;
            }

            btnInstallAdk.IsEnabled = false;
            string saved = lblAdkHint.Text;
            string setup = Path.Combine(Path.GetTempPath(), "adksetup.exe");

            lblAdkHint.Text = "Downloading the Windows ADK installer\u2026";
            try
            {
                using (var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) })
                using (var s = await c.GetStreamAsync(AdkSetupUrl))
                using (var fs = File.Create(setup))
                    await s.CopyToAsync(fs);
            }
            catch (Exception ex)
            {
                lblAdkHint.Text = saved;
                MessageBox.Show("Could not download the ADK installer automatically.\r\n\r\n" + ex.Message +
                    "\r\n\r\nUse \u201cOpen ADK page\u201d to download it manually.",
                    "Window Image Builder", MessageBoxButton.OK, MessageBoxImage.Warning);
                _ = RefreshPrereqsAsync();
                return;
            }

            lblAdkHint.Text = "Installing the Deployment Tools (this can take several minutes)\u2026";
            try
            {
                var psi = new ProcessStartInfo(setup,
                    "/quiet /norestart /ceip off /features OptionId.DeploymentTools")
                {
                    UseShellExecute = true,
                    Verb = "runas"   // ADK setup requires elevation
                };
                var p = Process.Start(psi);
                if (p != null) await Task.Run(() => p.WaitForExit());
            }
            catch (Exception ex)
            {
                MessageBox.Show("The ADK installer did not complete.\r\n\r\n" + ex.Message,
                    "Window Image Builder", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            _ = RefreshPrereqsAsync();
        }
    }
}
