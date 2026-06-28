using System;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace WinImageDriverIntegrator.Views
{
    public partial class LogView : UserControl
    {
        public event Action<string> NavRequested;

        private int _firstErrorOffset = -1;   // char offset of the first error/warning line
        private int _firstErrorLen;
        private bool _hasError;

        private bool _viewingHistory;     // true when txtLog shows a saved/opened log, not the live buffer
        private bool _loadingCombo;       // suppress SelectionChanged while (re)populating the combo

        public LogView()
        {
            InitializeComponent();
            txtLog.Text = BuildLog.Text;
            UpdateEmptyHint();

            BuildLog.LineAdded += OnLineAdded;
            BuildLog.Cleared += OnCleared;
            BuildRun.PhaseChanged += OnPhase;
            BuildRun.StatusChanged += OnStatus;
            BuildRun.ProgressChanged += OnProgress;

            ApplyPhase(BuildRun.Current);
            lblStatus.Text = BuildRun.StatusText ?? "";

            BuildHistory.Changed += OnHistoryChanged;
            RefreshHistory();
            AutoLoadIfEmpty();
        }

        // Called by the shell when the user navigates here, so the buttons match the current phase.
        public void SyncState()
        {
            ApplyPhase(BuildRun.Current);
            lblStatus.Text = BuildRun.StatusText ?? "";
            RefreshHistory();
            AutoLoadIfEmpty();
        }

        // ---- log streaming ----
        private void OnLineAdded(string line)
        {
            Dispatcher.Invoke(() =>
            {
                if (_viewingHistory) return;   // don't disturb a saved log being read
                line = line ?? "";
                if (_firstErrorOffset < 0 && IsErrorLine(line))
                {
                    _firstErrorOffset = txtLog.Text.Length;   // offset where this line begins
                    _firstErrorLen = line.Length;
                    _hasError = true;
                    if (BuildRun.Current == BuildRun.Phase.Succeeded || BuildRun.Current == BuildRun.Phase.Failed)
                        btnGoError.Visibility = Visibility.Visible;
                }
                txtLog.AppendText(line + Environment.NewLine);
                txtLog.ScrollToEnd();
                UpdateEmptyHint();
            });
        }

        private void OnCleared()
        {
            Dispatcher.Invoke(() =>
            {
                if (_viewingHistory) return;   // viewing a saved log; leave it on screen
                txtLog.Clear();
                _firstErrorOffset = -1; _firstErrorLen = 0; _hasError = false;
                errorBanner.Visibility = Visibility.Collapsed;
                btnGoError.Visibility = Visibility.Collapsed;
                UpdateEmptyHint();
            });
        }

        private static bool IsErrorLine(string line)
        {
            return line.IndexOf("error", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("failed", StringComparison.OrdinalIgnoreCase) >= 0
                || line.IndexOf("WARNING", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // ---- build state ----
        private void OnPhase(BuildRun.Phase p)
        {
            Dispatcher.Invoke(() =>
            {
                if (p == BuildRun.Phase.Running && _viewingHistory) ExitHistory();
                ApplyPhase(p);
            });
        }
        private void OnStatus(string t) { Dispatcher.Invoke(() => lblStatus.Text = t ?? ""); }
        private void OnProgress(int p)
        {
            Dispatcher.Invoke(() =>
            {
                if (p < 0) barBuild.IsIndeterminate = true;
                else { barBuild.IsIndeterminate = false; barBuild.Value = Math.Max(0, Math.Min(100, p)); }
            });
        }

        private void ApplyPhase(BuildRun.Phase p)
        {
            bool running = p == BuildRun.Phase.Running;
            bool ok = p == BuildRun.Phase.Succeeded;
            bool failed = p == BuildRun.Phase.Failed;
            bool cancelled = p == BuildRun.Phase.Cancelled;
            bool done = ok || failed || cancelled;

            btnCancel.Visibility = running ? Visibility.Visible : Visibility.Collapsed;
            if (running) { btnCancel.IsEnabled = true; btnCancel.Content = "Cancel"; }
            btnCompleted.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
            btnNewBuild.Visibility = done ? Visibility.Visible : Visibility.Collapsed;
            btnGoError.Visibility = (done && _hasError) ? Visibility.Visible : Visibility.Collapsed;

            if (running) barBuild.IsIndeterminate = true;

            if (failed)
            {
                txtError.Text = (string.IsNullOrEmpty(BuildRun.StatusText) ? "Build failed." : BuildRun.StatusText)
                    + (_firstErrorOffset >= 0 ? "   (use View error to jump to it in the log)" : "");
                errorBanner.Visibility = Visibility.Visible;
            }
            else
            {
                errorBanner.Visibility = Visibility.Collapsed;
            }
        }

        private void btnCancel_Click(object sender, RoutedEventArgs e)
        {
            BuildRun.Cancel();
            btnCancel.IsEnabled = false;
            btnCancel.Content = "Cancelling\u2026";
        }

        private void btnNewBuild_Click(object sender, RoutedEventArgs e)
        {
            btnCancel.IsEnabled = true;
            btnCancel.Content = "Cancel";
            var h = NavRequested; if (h != null) h("newbuild");
        }

        private void btnGoError_Click(object sender, RoutedEventArgs e)
        {
            if (_firstErrorOffset < 0 || _firstErrorOffset > txtLog.Text.Length) return;
            txtLog.Focus();
            int len = Math.Min(_firstErrorLen, Math.Max(0, txtLog.Text.Length - _firstErrorOffset));
            txtLog.Select(_firstErrorOffset, len);
            int lineIndex = txtLog.GetLineIndexFromCharacterIndex(_firstErrorOffset);
            if (lineIndex >= 0) txtLog.ScrollToLine(lineIndex);
        }

        // ---- log utilities ----
        private void UpdateEmptyHint()
        {
            lblEmpty.Visibility = string.IsNullOrEmpty(txtLog.Text)
                ? Visibility.Visible : Visibility.Collapsed;
        }

        private void btnCopy_Click(object sender, RoutedEventArgs e)
        {
            try { if (!string.IsNullOrEmpty(txtLog.Text)) Clipboard.SetText(txtLog.Text); } catch { }
        }

        private void btnSave_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new SaveFileDialog
            {
                Title = "Export build log",
                Filter = "Log file (*.log)|*.log|Text file (*.txt)|*.txt|All files|*.*",
                FileName = "Window-Image-Builder-" + DateTime.Now.ToString("yyyyMMdd-HHmmss") + ".log"
            };
            if (dlg.ShowDialog() == true)
            {
                try { File.WriteAllText(dlg.FileName, txtLog.Text); }
                catch (Exception ex) { MessageBox.Show("Couldn't save the log: " + ex.Message); }
            }
        }

        private void btnClear_Click(object sender, RoutedEventArgs e)
        {
            BuildLog.Clear();
        }

        // ---- build history (saved logs) ----
        private void OnHistoryChanged() { Dispatcher.Invoke(RefreshHistory); }

        private void RefreshHistory()
        {
            _loadingCombo = true;
            try
            {
                var prevItem = cboHistory.SelectedItem as ComboBoxItem;
                object prevTag = prevItem != null ? prevItem.Tag : null;

                cboHistory.Items.Clear();
                foreach (var rec in BuildHistory.Items)   // newest first
                    cboHistory.Items.Add(new ComboBoxItem { Content = rec.Label, Tag = rec });

                cboHistory.IsEnabled = cboHistory.Items.Count > 0;

                if (_viewingHistory && prevTag != null)
                    foreach (ComboBoxItem it in cboHistory.Items)
                        if (ReferenceEquals(it.Tag, prevTag)) { cboHistory.SelectedItem = it; break; }
            }
            catch { }
            finally { _loadingCombo = false; }
        }

        // After a restart the live buffer is empty - show the most recent saved log so "View Log"
        // from Home isn't blank.
        private void AutoLoadIfEmpty()
        {
            if (_viewingHistory) return;
            if (!string.IsNullOrEmpty(BuildLog.Text)) return;   // a build ran this session - keep it live
            var items = BuildHistory.Items;
            if (items.Count == 0) return;
            _loadingCombo = true;
            try { if (cboHistory.Items.Count > 0) cboHistory.SelectedIndex = 0; }
            finally { _loadingCombo = false; }
            LoadHistoryRecord(items[0]);
        }

        private void cboHistory_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            if (_loadingCombo) return;
            var item = cboHistory.SelectedItem as ComboBoxItem;
            var rec = item != null ? item.Tag as BuildRecord : null;
            if (rec != null) LoadHistoryRecord(rec);
        }

        private void LoadHistoryRecord(BuildRecord rec)
        {
            string text = BuildHistory.ReadLog(rec);
            if (text == null) { ShowHistory("", "Saved log unavailable (no longer on disk)"); return; }
            ShowHistory(text, "Viewing saved log \u00B7 " + rec.Label);
        }

        private void btnOpenLog_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Open a log file",
                Filter = "Log file (*.log)|*.log|Text file (*.txt)|*.txt|All files|*.*"
            };
            if (dlg.ShowDialog() == true)
            {
                try
                {
                    string text = File.ReadAllText(dlg.FileName);
                    _loadingCombo = true;
                    try { cboHistory.SelectedIndex = -1; } finally { _loadingCombo = false; }
                    ShowHistory(text, "Viewing: " + Path.GetFileName(dlg.FileName));
                }
                catch (Exception ex) { MessageBox.Show("Couldn't open the log: " + ex.Message); }
            }
        }

        // Switch the viewer to a saved/opened log (read-only; live streaming is suppressed).
        private void ShowHistory(string text, string viewingLabel)
        {
            _viewingHistory = true;
            txtLog.Text = text ?? "";
            txtLog.ScrollToHome();
            lblViewing.Text = viewingLabel;
            lblViewing.Visibility = Visibility.Visible;
            btnLiveLog.Visibility = Visibility.Visible;
            errorBanner.Visibility = Visibility.Collapsed;
            btnGoError.Visibility = Visibility.Collapsed;
            UpdateEmptyHint();
        }

        private void btnLiveLog_Click(object sender, RoutedEventArgs e) { ExitHistory(); }

        // Return to the live / current-session buffer.
        private void ExitHistory()
        {
            if (!_viewingHistory) return;
            _viewingHistory = false;
            _loadingCombo = true;
            try { cboHistory.SelectedIndex = -1; } finally { _loadingCombo = false; }
            lblViewing.Visibility = Visibility.Collapsed;
            btnLiveLog.Visibility = Visibility.Collapsed;
            txtLog.Text = BuildLog.Text;
            txtLog.ScrollToEnd();
            UpdateEmptyHint();
        }
    }
}
