using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Shell;
using WinImageDriverIntegrator.Views;

namespace WinImageDriverIntegrator
{
    public partial class MainWindow : Window
    {
        private readonly HomeView _home = new HomeView();
        private ImageView _image = new ImageView();
        private DriversView _drivers = new DriversView();
        private IntegrateView _integrate = new IntegrateView();
        private readonly LogView _log = new LogView();
        private SettingsView _settings = new SettingsView();
        private readonly AboutView _about = new AboutView();

        public MainWindow()
        {
            InitializeComponent();
            _home.NavRequested += SelectByTag;
            _image.NavRequested += SelectByTag;
            _drivers.NavRequested += SelectByTag;
            _settings.NavRequested += SelectByTag;
            _integrate.NavRequested += SelectByTag;
            _log.NavRequested += SelectByTag;
            BuildSession.BuildingChanged += OnBuildingChanged;
            StateChanged += MainWindow_StateChanged;
            NavList.SelectedIndex = 0; // fires SelectionChanged -> shows Home
            UpdateThemeGlyph();        // reflect the theme applied at startup
        }

        // During a build, lock the app down: only the Build page, the Log console (which now hosts
        // Cancel) and About stay reachable.
        private void OnBuildingChanged(bool building)
        {
            foreach (object o in NavList.Items)
            {
                var li = o as ListBoxItem;
                if (li == null) continue;
                string tag = li.Tag as string;
                if (tag == "home" || tag == "image" || tag == "drivers" || tag == "settings")
                    li.IsEnabled = !building;
            }
        }

        // ----- navigation -----
        private void NavList_SelectionChanged(object sender, SelectionChangedEventArgs e)
        {
            var item = NavList.SelectedItem as ListBoxItem;
            string key = item != null ? item.Tag as string : null;

            // Capture the latest Image/Drivers/Settings selections before showing any page.
            if (_image != null) _image.CommitToSession();
            if (_drivers != null) _drivers.CommitToSession();
            if (_settings != null) _settings.CommitToSession();

            switch (key)
            {
                case "home":      MainContent.Content = _home;      _home.Refresh(); break;
                case "image":     MainContent.Content = _image;     break;
                case "drivers":   MainContent.Content = _drivers;   break;
                case "integrate": MainContent.Content = _integrate; _integrate.Refresh(); break;
                case "log":       MainContent.Content = _log;       _log.SyncState(); break;
                case "settings":  MainContent.Content = _settings;  break;
                case "about":     MainContent.Content = _about;     break;
            }
        }

        // Called when Home's buttons request a jump; selecting the rail item drives the switch.
        private void SelectByTag(string key)
        {
            if (key == "newbuild")
            {
                if (BuildSession.BuiltSinceReset) ResetForNewBuild();
                key = "image";
            }
            else if (key == "template-loaded")
            {
                // A template was just read into the session. Rebuild the wizard views so they reflect it
                // (without clearing the session), then land on the Image page: ImageView re-reads the
                // editions from the restored source image and re-ticks the ones the template saved, so the
                // edition list is always populated (even for templates from older app builds). Showing
                // Image (not Build) lets the user watch the editions appear and confirm them; commit-on-nav
                // then carries the ticked editions through to the Build page.
                RecreateWizardViews();
                key = "image";
                foreach (object o in NavList.Items)
                {
                    var li = o as ListBoxItem;
                    if (li != null && (li.Tag as string) == "image") { NavList.SelectedItem = li; break; }
                }
                return;
            }
            foreach (object o in NavList.Items)
            {
                var li = o as ListBoxItem;
                if (li != null && (li.Tag as string) == key)
                {
                    NavList.SelectedItem = li;
                    return;
                }
            }
        }

        // After a successful build, clear the previous selections so the next build starts clean.
        // Recreating the wizard views is the simplest reliable reset (their UI holds the state that
        // gets committed back on navigation).
        private void ResetForNewBuild()
        {
            BuildSession.Current.Reset();
            BuildSession.BuiltSinceReset = false;
            RecreateWizardViews();
        }

        // Rebuild the four wizard views so each re-reads the current BuildSession on construction.
        private void RecreateWizardViews()
        {
            _image.NavRequested -= SelectByTag; _image = new ImageView(); _image.NavRequested += SelectByTag;
            _drivers.NavRequested -= SelectByTag; _drivers = new DriversView(); _drivers.NavRequested += SelectByTag;
            _settings.NavRequested -= SelectByTag; _settings = new SettingsView(); _settings.NavRequested += SelectByTag;
            _integrate.NavRequested -= SelectByTag; _integrate = new IntegrateView(); _integrate.NavRequested += SelectByTag;
        }

        // ----- title-bar buttons -----
        private void BtnMin_Click(object sender, RoutedEventArgs e) { SystemCommands.MinimizeWindow(this); }
        private void BtnClose_Click(object sender, RoutedEventArgs e) { SystemCommands.CloseWindow(this); }
        private void BtnMax_Click(object sender, RoutedEventArgs e)
        {
            if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
            else SystemCommands.MaximizeWindow(this);
        }

        // ----- light / dark / follow-Windows mode -----
        private void BtnTheme_Click(object sender, RoutedEventArgs e)
        {
            ThemeManager.Cycle();   // Light -> Dark -> System -> Light ...
            UpdateThemeGlyph();
        }

        private void UpdateThemeGlyph()
        {
            if (BtnTheme == null) return;
            // The glyph names the destination of the next click (matches the cycle order):
            //   Light  -> moon (next: Dark)
            //   Dark   -> sync (next: System / follow Windows)
            //   System -> sun  (next: Light)
            switch (ThemeManager.Mode)
            {
                // Fully qualified: WPF's Window base class now has its own (experimental)
                // ThemeMode instance property, so a bare "ThemeMode.Dark" would bind to that.
                case WinImageDriverIntegrator.ThemeMode.Dark:
                    BtnTheme.Content = "\uE895"; // Sync glyph - "follow Windows"
                    BtnTheme.ToolTip = "Follow Windows theme";
                    break;
                case WinImageDriverIntegrator.ThemeMode.System:
                    BtnTheme.Content = "\uE706"; // sun
                    BtnTheme.ToolTip = "Switch to light mode";
                    break;
                default: // ThemeMode.Light
                    BtnTheme.Content = "\uE708"; // moon
                    BtnTheme.ToolTip = "Switch to dark mode";
                    break;
            }
        }

        // Maximized windows with WindowChrome clip a few px past the work area; nudge the
        // root in, and swap the maximize glyph for a restore glyph.
        private void MainWindow_StateChanged(object sender, EventArgs e)
        {
            if (WindowState == WindowState.Maximized)
            {
                RootBorder.Margin = new Thickness(7);
                BtnMax.Content = "\uE923"; // restore glyph
            }
            else
            {
                RootBorder.Margin = new Thickness(0);
                BtnMax.Content = "\uE922"; // maximize glyph
            }
        }
    }
}
