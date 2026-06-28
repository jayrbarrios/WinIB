using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator
{
    public partial class DownloadWindow : Window
    {
        private sealed class DlRow
        {
            public bool IsChecked { get; set; }
            public DriverPack Pack { get; set; }
            public string Display { get; set; }
            public string Search { get; set; }
        }

        private readonly ObservableCollection<DlRow> _rows = new ObservableCollection<DlRow>();
        private readonly HashSet<DriverPack> _selected = new HashSet<DriverPack>();
        private List<DriverPack> _all = new List<DriverPack>();
        private CancellationTokenSource _cts;
        private bool _busy;

        public DownloadWindow()
        {
            InitializeComponent();
            lstPacks.ItemsSource = _rows;
            Closing += DownloadWindow_Closing;
        }

        // ----- load catalog -----
        private async void btnLoad_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            if (cmbVendor.SelectedIndex == 2)
            {
                SetStatus("Surface is coming soon \u2013 Lenovo and HP are available now.");
                return;
            }

            bool hp = cmbVendor.SelectedIndex == 1;
            string vendor = hp ? "HP" : "Lenovo";

            SetBusy(true);
            _cts = new CancellationTokenSource();
            try
            {
                string osf = (cmbOS.SelectedIndex == 1) ? "Win10" : "Win11";
                SetStatus(hp
                    ? "Fetching the HP catalog (downloading + expanding the cab)\u2026"
                    : "Fetching the Lenovo catalog\u2026");
                bar.IsIndeterminate = true;

                var packs = hp
                    ? await HpCatalog.FetchAsync(HpCatalog.DefaultCatalogUrl, osf, _cts.Token)
                    : await LenovoCatalog.FetchAsync(LenovoCatalog.DefaultCatalogUrl, osf, _cts.Token);
                _all = packs ?? new List<DriverPack>();
                _selected.Clear();
                Populate();

                bar.IsIndeterminate = false; bar.Value = 0;
                SetStatus(string.Format("Loaded {0} {1} pack(s) for {2}. Tick what you need.",
                    _all.Count, vendor, osf == "Win10" ? "Windows 10" : "Windows 11"));
            }
            catch (OperationCanceledException) { SetStatus("Cancelled."); }
            catch (Exception ex) { SetStatus("Couldn't load the catalog: " + ex.Message); }
            finally { bar.IsIndeterminate = false; SetBusy(false); DisposeCts(); }
        }

        private void Populate()
        {
            string q = (txtSearch.Text ?? "").Trim().ToLowerInvariant();
            IEnumerable<DriverPack> view = _all;
            if (q.Length > 0)
                view = view.Where(p => Key(p).Contains(q));

            _rows.Clear();
            foreach (var p in view)
                _rows.Add(new DlRow { Pack = p, Display = p.Label, IsChecked = _selected.Contains(p) });
        }

        private static string Key(DriverPack p)
        {
            return ((p.Label ?? "") + " " + (p.Family ?? "") + " " + (p.FileName ?? "")).ToLowerInvariant();
        }

        private void Pack_Toggled(object sender, RoutedEventArgs e)
        {
            var fe = sender as FrameworkElement;
            var row = fe != null ? fe.DataContext as DlRow : null;
            if (row == null || row.Pack == null) return;
            if (((CheckBox)sender).IsChecked == true) _selected.Add(row.Pack);
            else _selected.Remove(row.Pack);
        }

        private void txtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (phSearch != null)
                phSearch.Visibility = string.IsNullOrEmpty(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (_all.Count > 0) Populate();
        }

        private void btnBrowse_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Choose where to save the downloaded driver packs" };
            if (!string.IsNullOrWhiteSpace(txtFolder.Text) && Directory.Exists(txtFolder.Text))
                dlg.InitialDirectory = txtFolder.Text;
            if (dlg.ShowDialog() == true) txtFolder.Text = dlg.FolderName;
        }

        // ----- download -----
        private async void btnDownload_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) { if (_cts != null) _cts.Cancel(); return; }

            var rows = _selected.ToList();
            if (rows.Count == 0) { SetStatus("Tick at least one pack first."); return; }
            string folder = (txtFolder.Text ?? "").Trim();
            if (folder.Length == 0) { SetStatus("Choose a save folder first (Browse\u2026)."); return; }
            try { Directory.CreateDirectory(folder); }
            catch (Exception ex) { SetStatus("Can't use that folder: " + ex.Message); return; }

            SetBusy(true);
            _cts = new CancellationTokenSource();
            int done = 0, n = rows.Count, ok = 0;
            try
            {
                foreach (var r in rows)
                {
                    _cts.Token.ThrowIfCancellationRequested();
                    done++;
                    int idx = done;
                    string dest = Path.Combine(folder, r.FileName);
                    await SimpleDownloader.DownloadAsync(
                        r.Url, dest,
                        p => SetProg(p),
                        s => SetStatus(string.Format("[{0}/{1}] {2}", idx, n, s)),
                        _cts.Token);
                    ok++;
                }
                SetProg(100);
                SetStatus(string.Format("Done \u2013 {0} file(s) saved to {1}", ok, folder));
                try { Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true }); } catch { }
            }
            catch (OperationCanceledException)
            {
                SetStatus(string.Format("Cancelled \u2013 {0} of {1} finished. Re-run to resume the rest.", ok, n));
            }
            catch (Exception ex) { SetStatus("Download error: " + ex.Message); }
            finally { SetBusy(false); DisposeCts(); }
        }

        private void btnClose_Click(object sender, RoutedEventArgs e) { Close(); }

        private void DownloadWindow_Closing(object sender, CancelEventArgs e)
        {
            if (_busy)
            {
                if (_cts != null) _cts.Cancel();
                e.Cancel = true;
                SetStatus("Cancelling\u2026");
            }
        }

        // ----- helpers -----
        private void SetBusy(bool b)
        {
            _busy = b;
            cmbVendor.IsEnabled = !b;
            cmbOS.IsEnabled = !b;
            btnLoad.IsEnabled = !b;
            txtSearch.IsEnabled = !b;
            txtFolder.IsEnabled = !b;
            btnBrowse.IsEnabled = !b;
            btnClose.IsEnabled = !b;
            btnDownload.Content = b ? "Cancel" : "Download selected";
        }

        private void SetProg(int p)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(new Action(() => SetProg(p))); return; }
            if (p < 0) { bar.IsIndeterminate = true; }
            else { bar.IsIndeterminate = false; bar.Value = Math.Max(0, Math.Min(100, p)); }
        }

        private void SetStatus(string text)
        {
            if (!Dispatcher.CheckAccess()) { Dispatcher.Invoke(new Action(() => SetStatus(text))); return; }
            lblStatus.Text = text ?? "";
        }

        private void DisposeCts()
        {
            var c = _cts; _cts = null;
            if (c != null) c.Dispose();
        }
    }
}
