using System.Windows;

namespace WinImageDriverIntegrator
{
    public partial class App : Application
    {
        protected override void OnStartup(StartupEventArgs e)
        {
            // Theme.xaml is already merged into Application.Resources at this point,
            // so the palette brushes exist and can be recoloured before the window shows.
            ThemeManager.LoadAndApply();
            base.OnStartup(e);
        }
    }
}
