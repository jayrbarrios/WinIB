using System;
using System.Windows;
using System.Windows.Controls;

namespace WinImageDriverIntegrator.Views
{
    public partial class HomeView : UserControl
    {
        // MainWindow subscribes; the buttons drive the rail selection through this.
        public event Action<string> NavRequested;

        public HomeView()
        {
            InitializeComponent();
            Refresh();
        }

        // Populate the dashboard from the live session selections and the last persisted build.
        public void Refresh()
        {
            var s = BuildSession.Current;

            bool online = s.OnlinePacks != null && s.OnlinePacks.Count > 0;
            bool local = s.LocalPaths != null && s.LocalPaths.Count > 0;
            lblDriverSrc.Text = (online && local) ? "Dell catalog + local"
                              : online ? "Online \u00B7 Dell catalog"
                              : local ? "Local drive"
                              : "Not set";

            if (!string.IsNullOrWhiteSpace(s.SourcePath))
            {
                string name = System.IO.Path.GetFileName(s.SourcePath);
                int ed = s.Editions != null ? s.Editions.Count : 0;
                lblBaseImg.Text = ed > 0 ? name + "  \u00B7  " + ed + (ed == 1 ? " edition" : " editions") : name;
            }
            else lblBaseImg.Text = "Not set";

            var p = s.Provision;
            lblProv.Text = (p != null && p.Enabled)
                ? (p.CreateAdmin && !string.IsNullOrWhiteSpace(p.AdminUser) ? p.AdminUser + " \u00B7 On" : "On")
                : "Off";

            if (LastBuild.HasBuild)
            {
                toastDone.Visibility = Visibility.Visible;
                int d = LastBuild.Drivers;
                string meta = LastBuild.Output
                    + "  \u00B7  " + d + (d == 1 ? " driver" : " drivers") + " injected"
                    + (LastBuild.Provisioning ? "  \u00B7  provisioning applied" : "")
                    + "  \u00B7  " + LastBuild.WhenUtc.ToLocalTime().ToString("dd MMM yyyy HH:mm");
                lblLastMeta.Text = meta;
            }
            else
            {
                toastDone.Visibility = Visibility.Collapsed;
                lblLastMeta.Text = "No builds yet \u2013 start your first build to see it here.";
            }
        }

        private void Raise(string key)
        {
            var h = NavRequested;
            if (h != null) h(key);
        }

        private void BtnNewBuild_Click(object sender, RoutedEventArgs e) { Raise("newbuild"); }      // fresh start
        private void BtnViewLog_Click(object sender, RoutedEventArgs e) { Raise("log"); }
    }
}
