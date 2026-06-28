using System;
using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Navigation;

namespace WinImageDriverIntegrator.Views
{
    public partial class AboutView : UserControl
    {
        public AboutView()
        {
            InitializeComponent();
            try
            {
                var v = Assembly.GetExecutingAssembly().GetName().Version;
                if (v != null) lblVersion.Text = "Community Version " + v.Major + "." + v.Minor + "." + v.Build;
            }
            catch { }
        }

        private void Link_RequestNavigate(object sender, RequestNavigateEventArgs e)
        {
            try
            {
                Process.Start(new ProcessStartInfo(e.Uri.AbsoluteUri) { UseShellExecute = true });
                e.Handled = true;
            }
            catch { }
        }

        // The guide ships alongside the app in a Docs folder (see the project's Content items).
        private static string GuidePath(string file)
        {
            return System.IO.Path.Combine(AppContext.BaseDirectory, "Docs", file);
        }

        private void btnOpenGuide_Click(object sender, RoutedEventArgs e)
        {
            string p = GuidePath("Window-Image-Builder-Guide.html");
            if (!System.IO.File.Exists(p)) { MessageBox.Show("The guide wasn't found next to the app."); return; }
            try { Process.Start(new ProcessStartInfo(p) { UseShellExecute = true }); }
            catch (Exception ex) { MessageBox.Show("Couldn't open the guide: " + ex.Message); }
        }

        private void btnGuideDocx_Click(object sender, RoutedEventArgs e)
        {
            string src = GuidePath("Window-Image-Builder-Guide.docx");
            if (!System.IO.File.Exists(src)) { MessageBox.Show("The Word guide wasn't found next to the app."); return; }
            var dlg = new Microsoft.Win32.SaveFileDialog
            {
                Title = "Save the Word guide",
                Filter = "Word document (*.docx)|*.docx|All files|*.*",
                FileName = "Window-Image-Builder-Guide.docx"
            };
            if (dlg.ShowDialog() == true)
            {
                try { System.IO.File.Copy(src, dlg.FileName, true); }
                catch (Exception ex) { MessageBox.Show("Couldn't save the guide: " + ex.Message); }
            }
        }
    }
}
