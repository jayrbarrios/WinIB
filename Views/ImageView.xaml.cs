using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator.Views
{
    public partial class ImageView : UserControl
    {
        /// <summary>One edition row bound to a checkbox in the list.</summary>
        public sealed class EditionRow
        {
            public bool IsChecked { get; set; }
            public WimImageInfo Info { get; set; }
            public string Display { get; set; }
        }

        // MainWindow subscribes; the "Next" button drives the rail selection through this.
        public event Action<string> NavRequested;

        private readonly ObservableCollection<EditionRow> _editions = new ObservableCollection<EditionRow>();
        private bool _restoring;   // true while InitFromSession runs, so Target_Changed won't clear

        public ImageView()
        {
            InitializeComponent();
            lstEditions.ItemsSource = _editions;
            rbIso.IsChecked = true; // default to ISO; fires Target_Changed (fields already exist)
            InitFromSession();
        }

        // Repopulate from a loaded template. If the source image still exists we re-read its real
        // editions and re-tick the ones the template saved - so the list is always populated, even for
        // templates from older app builds that didn't persist editions. If the image is missing we fall
        // back to showing the saved list.
        private async void InitFromSession()
        {
            var s = BuildSession.Current;
            if (s == null) return;
            bool hasPath = !string.IsNullOrEmpty(s.SourcePath);
            bool hasSaved = s.Editions != null && s.Editions.Count > 0;
            if (!hasPath && !hasSaved) return;

            _restoring = true;
            rbIso.IsChecked = s.IsoMode;
            if (rbOffline != null) rbOffline.IsChecked = !s.IsoMode;
            if (txtPath != null) txtPath.Text = s.SourcePath ?? "";

            // Snapshot the saved selection so we can re-apply it after a re-read.
            var saved = s.Editions ?? new List<WimImageInfo>();

            // Show the saved list immediately, so something appears even if the image file is gone.
            _editions.Clear();
            foreach (var ed in saved)
                _editions.Add(new EditionRow { Info = ed, Display = ed.ToString(), IsChecked = true });
            if (_editions.Count > 0) SetStatus(_editions.Count + " edition(s) restored from the template.");

            // Let the load-time radio coordination settle before touching anything else.
            await Dispatcher.BeginInvoke(new Action(() => { }),
                System.Windows.Threading.DispatcherPriority.Background);

            // Re-read the real editions from the restored image, if it's still there.
            if (hasPath && File.Exists(s.SourcePath))
            {
                bool iso = s.IsoMode;
                SetBusy(true);
                SetStatus(iso ? "Re-reading editions from the image\u2026" : "Re-reading image editions\u2026");
                try
                {
                    var eds = await Task.Run(() =>
                        iso ? ImageTools.GetIsoEditions(s.SourcePath) : ImageTools.GetWimEditions(s.SourcePath));

                    _editions.Clear();
                    int restored = 0;
                    foreach (var ed in eds)
                    {
                        bool tick = false;
                        foreach (var sv in saved)
                            if (sv != null && sv.Index == ed.Index &&
                                string.Equals(sv.Name ?? "", ed.Name ?? "", StringComparison.OrdinalIgnoreCase))
                            { tick = true; break; }
                        if (tick) restored++;
                        _editions.Add(new EditionRow { Info = ed, Display = ed.ToString(), IsChecked = tick });
                    }

                    SetStatus(_editions.Count == 0
                        ? "No editions were found in that image."
                        : _editions.Count + " edition(s) found" +
                          (restored > 0 ? ", " + restored + " restored from the template."
                                        : " \u2013 tick the one(s) to inject."));
                }
                catch (Exception ex)
                {
                    // Keep the saved list we already showed.
                    SetStatus("Loaded the template's editions (couldn't re-read the image: " + ex.Message + ").");
                }
                finally
                {
                    SetBusy(false);
                }
            }
            else if (hasPath && _editions.Count == 0)
            {
                SetStatus("Saved image not found at " + s.SourcePath + " \u2013 re-select it to read the editions.");
            }

            _restoring = false;
            CommitToSession();   // reflect the restored / re-read selection back into the session
        }

        private void Target_Changed(object sender, RoutedEventArgs e)
        {
            if (_restoring) return;   // programmatic restore - don't clobber the restored selection
            // Switching target invalidates the current selection.
            if (txtPath == null) return;
            txtPath.Text = "";
            _editions.Clear();
            SetStatus("Choose a file with Select\u2026 to read the editions.");
        }

        private async void btnSelect_Click(object sender, RoutedEventArgs e)
        {
            bool iso = rbIso.IsChecked == true;
            var dlg = new OpenFileDialog
            {
                Title = iso ? "Select a Windows ISO" : "Select install.wim / install.esd",
                Filter = iso
                    ? "Windows ISO (*.iso)|*.iso|All files (*.*)|*.*"
                    : "Windows image (*.wim;*.esd)|*.wim;*.esd|All files (*.*)|*.*"
            };
            if (dlg.ShowDialog() != true) return;

            txtPath.Text = dlg.FileName;
            await ReadEditionsAsync(dlg.FileName, iso);
        }

        private async Task ReadEditionsAsync(string path, bool iso)
        {
            SetBusy(true);
            _editions.Clear();
            SetStatus(iso ? "Mounting ISO and reading editions\u2026" : "Reading image editions\u2026");
            try
            {
                var eds = await Task.Run(() =>
                    iso ? ImageTools.GetIsoEditions(path) : ImageTools.GetWimEditions(path));

                foreach (var ed in eds)
                    _editions.Add(new EditionRow { Info = ed, Display = ed.ToString() });

                SetStatus(_editions.Count > 0
                    ? _editions.Count + " edition(s) found \u2013 tick the one(s) to inject."
                    : "No editions were found in that image.");
            }
            catch (Exception ex)
            {
                SetStatus("Couldn't read editions: " + ex.Message);
            }
            finally
            {
                SetBusy(false);
            }
        }

        public void CommitToSession()
        {
            var s = BuildSession.Current;
            s.IsoMode = rbIso.IsChecked == true;
            s.SourcePath = txtPath != null ? (txtPath.Text ?? "") : "";
            var picks = new List<WimImageInfo>();
            foreach (var r in _editions) if (r.IsChecked) picks.Add(r.Info);
            s.Editions = picks;
        }

        private void btnNext_Click(object sender, RoutedEventArgs e)
        {
            var h = NavRequested;
            if (h != null) h("drivers");
        }

        private void SetBusy(bool b)
        {
            rbIso.IsEnabled = !b;
            rbOffline.IsEnabled = !b;
            btnSelect.IsEnabled = !b;
        }

        private void SetStatus(string text)
        {
            lblStatus.Text = text;
        }
    }
}
