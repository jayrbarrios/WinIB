using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator.Views
{
    public partial class DriversView : UserControl
    {
        public sealed class PackRow
        {
            public bool IsChecked { get; set; }
            public DriverPack Pack { get; set; }
            public string Display { get; set; }
            public string Search { get; set; }
        }

        public event Action<string> NavRequested;

        private readonly ObservableCollection<PackRow> _rows = new ObservableCollection<PackRow>();
        private readonly ObservableCollection<string> _local = new ObservableCollection<string>();
        private readonly HashSet<DriverPack> _selected = new HashSet<DriverPack>();
        private List<DriverPack> _allPacks = new List<DriverPack>();
        private DriverPack _detected;   // the pack ticked by Detect (drives the Detect/Deselect label)
        private bool _busy;

        public DriversView()
        {
            InitializeComponent();
            lstPacks.ItemsSource = _rows;
            lstLocal.ItemsSource = _local;
            rbOnline.IsChecked = true; // shows the online panel
            InitFromSession();
        }

        // Repopulate from a loaded template: local folders show immediately; online Dell packs are
        // restored into the selection (and drive the build), and re-tick by value on the next Reload.
        private void InitFromSession()
        {
            var s = BuildSession.Current;
            if (s == null) return;
            _local.Clear();
            if (s.LocalPaths != null) foreach (var p in s.LocalPaths) _local.Add(p);
            _selected.Clear();
            if (s.OnlinePacks != null) foreach (var p in s.OnlinePacks) _selected.Add(p);
            if (chkBootImage != null && s.Provision != null)
                chkBootImage.IsChecked = s.Provision.ServiceBootImage;
            Populate();
        }

        private void chkBootImage_Changed(object sender, RoutedEventArgs e)
        {
            var s = BuildSession.Current;
            if (s != null && s.Provision != null)
                s.Provision.ServiceBootImage = chkBootImage.IsChecked == true;
        }

        // Selection is matched by value (OS|Family|Revision), not object identity, so packs restored
        // from a template tick correctly against freshly-fetched catalog rows.
        private static string PackKey(DriverPack p)
        {
            return ((p.Vendor ?? "") + "|" + (p.OS ?? "") + "|" + (p.Family ?? "") + "|" + (p.Revision ?? "")).ToLowerInvariant();
        }
        private bool SelectedContains(DriverPack p)
        {
            string k = PackKey(p);
            foreach (var s in _selected) if (PackKey(s) == k) return true;
            return false;
        }
        private void SelectRemoveByValue(DriverPack p)
        {
            string k = PackKey(p);
            _selected.RemoveWhere(s => PackKey(s) == k);
        }

        // ----- source toggle -----
        private void Source_Changed(object sender, RoutedEventArgs e)
        {
            if (panelOnline == null || panelLocal == null) return;
            bool online = rbOnline.IsChecked == true;
            panelOnline.Visibility = online ? Visibility.Visible : Visibility.Collapsed;
            panelLocal.Visibility = online ? Visibility.Collapsed : Visibility.Visible;
        }

        // ----- online: catalog -----
        private async void btnReload_Click(object sender, RoutedEventArgs e)
        {
            if (_busy) return;
            SetBusy(true);
            string vendor = SelectedVendor();
            SetStatus("Loading the " + vendor + " catalog\u2026");
            try
            {
                List<DriverPack> packs;
                if (vendor == "HP")
                    packs = await HpCatalog.FetchAsync(HpCatalog.DefaultCatalogUrl, null, System.Threading.CancellationToken.None);
                else if (vendor == "Lenovo")
                    packs = await LenovoCatalog.FetchAsync(LenovoCatalog.DefaultCatalogUrl, null, System.Threading.CancellationToken.None);
                else
                    packs = await DellCatalog.FetchCombinedAsync(System.Threading.CancellationToken.None);

                _allPacks = packs ?? new List<DriverPack>();
                _detected = null;
                btnDetect.Content = "Detect";
                Populate();   // ticks persist by value, so prior picks (incl. other vendors) stay
                SetStatus(vendor + " catalog loaded: " + _allPacks.Count + " packs. Tick what you need, or click Detect.");
            }
            catch (Exception ex)
            {
                SetStatus("Couldn't load the " + vendor + " catalog: " + ex.Message);
            }
            finally { SetBusy(false); }
        }

        private string SelectedVendor()
        {
            var item = cmbVendor != null ? cmbVendor.SelectedItem as System.Windows.Controls.ComboBoxItem : null;
            string v = item != null ? (item.Content as string) : null;
            if (string.IsNullOrEmpty(v)) return "Dell";
            if (v.IndexOf("HP", StringComparison.OrdinalIgnoreCase) >= 0) return "HP";
            if (v.IndexOf("Lenovo", StringComparison.OrdinalIgnoreCase) >= 0) return "Lenovo";
            return "Dell";
        }

        private void cmbVendor_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (lstPacks == null) return;   // fires once during init before the list exists
            _allPacks = new List<DriverPack>();
            _detected = null;
            if (btnDetect != null) btnDetect.Content = "Detect";
            Populate();   // ticked packs persist by value across vendor switches
            SetStatus("Click Reload to load the " + SelectedVendor() + " catalog, then tick the pack(s) you need.");
        }

        private void Populate()
        {
            string os = (cmbOS.SelectedIndex == 1) ? "Win10" : "Win11";
            string q = (txtSearch.Text ?? "").Trim().ToLowerInvariant();

            IEnumerable<DriverPack> view = _allPacks.Where(p =>
                string.Equals(p.OS, os, StringComparison.OrdinalIgnoreCase));
            if (q.Length > 0)
                view = view.Where(p => Key(p).Contains(q));

            _rows.Clear();
            foreach (var p in view)
                _rows.Add(new PackRow
                {
                    Pack = p,
                    Display = p.ToString(),
                    IsChecked = SelectedContains(p)
                });
        }

        private static string Key(DriverPack p)
        {
            return ((p.Label ?? "") + " " + (p.Family ?? "") + " " + (p.FileName ?? "") + " " + (p.FeatureUpdates ?? "")).ToLowerInvariant();
        }

        private void Pack_Toggled(object sender, RoutedEventArgs e)
        {
            var fe = sender as FrameworkElement;
            var row = fe != null ? fe.DataContext as PackRow : null;
            if (row == null || row.Pack == null) return;
            if (((CheckBox)sender).IsChecked == true)
            {
                SelectRemoveByValue(row.Pack);   // drop any value-equal (e.g. template-loaded) instance
                _selected.Add(row.Pack);
            }
            else
            {
                SelectRemoveByValue(row.Pack);
                if (_detected != null && ReferenceEquals(row.Pack, _detected))
                {
                    _detected = null;
                    btnDetect.Content = "Detect";
                }
            }
        }

        private void cmbOS_Changed(object sender, SelectionChangedEventArgs e)
        {
            if (_allPacks.Count > 0) Populate();
        }

        private void txtSearch_TextChanged(object sender, TextChangedEventArgs e)
        {
            if (phSearch != null)
                phSearch.Visibility = string.IsNullOrEmpty(txtSearch.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (_allPacks.Count > 0) Populate();
        }

        private void btnDetect_Click(object sender, RoutedEventArgs e)
        {
            // Toggle OFF: a detected pack is currently ticked -> untick it.
            if (_detected != null)
            {
                _selected.Remove(_detected);
                _detected = null;
                btnDetect.Content = "Detect";
                Populate();
                SetStatus("Deselected the detected model.");
                return;
            }

            if (_allPacks.Count == 0) { SetStatus("Load the catalog first (Reload)."); return; }
            try
            {
                var id = DellCatalog.GetIdentity();
                var hit = DellCatalog.AutoMatch(_allPacks, id);
                if (hit != null)
                {
                    _selected.Add(hit);
                    _detected = hit;
                    btnDetect.Content = "Deselect";
                    Populate();
                    SetStatus("Detected and ticked: " + hit.Label);
                }
                else SetStatus("Couldn't auto-match this model \u2013 search or tick one from the list.");
            }
            catch (Exception ex) { SetStatus("Detect error: " + ex.Message); }
        }

        // ----- local sources -----
        private void btnAddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Add driver pack files",
                Multiselect = true,
                Filter = "Driver packs (*.zip;*.cab)|*.zip;*.cab|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog() == true)
                foreach (var f in dlg.FileNames)
                    if (!_local.Contains(f)) _local.Add(f);
        }

        private void btnAddFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFolderDialog { Title = "Add a folder of extracted drivers" };
            if (dlg.ShowDialog() == true && !_local.Contains(dlg.FolderName))
                _local.Add(dlg.FolderName);
        }

        private void btnRemoveLocal_Click(object sender, RoutedEventArgs e)
        {
            var sel = lstLocal.SelectedItem as string;
            if (sel != null) _local.Remove(sel);
        }

        // ----- download dialog -----
        private void btnDownload_Click(object sender, RoutedEventArgs e)
        {
            var win = new DownloadWindow { Owner = Window.GetWindow(this) };
            win.ShowDialog();
        }

        // ----- wizard -----
        public void CommitToSession()
        {
            var s = BuildSession.Current;
            s.OnlinePacks = _selected.ToList();
            s.LocalPaths = _local.ToList();
        }

        private void btnBack_Click(object sender, RoutedEventArgs e) { Raise("image"); }
        private void btnNext_Click(object sender, RoutedEventArgs e) { Raise("settings"); }
        private void Raise(string key) { var h = NavRequested; if (h != null) h(key); }

        // ----- helpers -----
        private void SetBusy(bool b)
        {
            _busy = b;
            btnReload.IsEnabled = !b;
            btnDetect.IsEnabled = !b;
            cmbOS.IsEnabled = !b;
            if (cmbVendor != null) cmbVendor.IsEnabled = !b;
            txtSearch.IsEnabled = !b;
        }

        private void SetStatus(string text) { lblStatus.Text = text; }
    }
}
