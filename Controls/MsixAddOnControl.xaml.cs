using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using WinImageDriverIntegrator.Engine;

namespace WinImageDriverIntegrator.Controls
{
    public partial class MsixAddOnControl : UserControl
    {
        public const int MaxPackages = MsixProvisioner.MaxPackages; // 10

        /// <summary>The selected packages. Read this back on the dialog's OK.</summary>
        public ObservableCollection<MsixPackage> Packages { get; } = new ObservableCollection<MsixPackage>();

        public MsixAddOnControl()
        {
            InitializeComponent();
            PackageList.ItemsSource = Packages;
            Packages.CollectionChanged += OnPackagesChanged;
            UpdateState();
        }

        private void OnPackagesChanged(object sender, NotifyCollectionChangedEventArgs e)
        {
            UpdateState();
        }

        private void AddButton_Click(object sender, RoutedEventArgs e)
        {
            if (Packages.Count >= MaxPackages)
                return;

            var dlg = new OpenFileDialog
            {
                Title = "Select MSIX / AppX package(s)",
                Filter = "MSIX / AppX packages|*.msix;*.msixbundle;*.appx;*.appxbundle|All files|*.*",
                Multiselect = true,
                CheckFileExists = true
            };

            if (dlg.ShowDialog() != true)
                return;

            foreach (string file in dlg.FileNames)
            {
                if (Packages.Count >= MaxPackages)
                {
                    MessageBox.Show(
                        $"Reached the limit of {MaxPackages} packages. Remaining files were not added.",
                        "MSIX limit", MessageBoxButton.OK, MessageBoxImage.Information);
                    break;
                }

                bool already = Packages.Any(p =>
                    string.Equals(p.PackagePath, file, StringComparison.OrdinalIgnoreCase));
                if (already)
                    continue;

                Packages.Add(new MsixPackage { PackagePath = file });
            }
        }

        private void RemoveButton_Click(object sender, RoutedEventArgs e)
        {
            if (((FrameworkElement)sender).DataContext is MsixPackage pkg)
                Packages.Remove(pkg);
        }

        private void UpdateState()
        {
            CountText.Text = $"{Packages.Count} / {MaxPackages}";
            AddButton.IsEnabled = Packages.Count < MaxPackages;
        }
    }
}
