using System.Windows.Controls;

namespace WinImageDriverIntegrator.Views
{
    public partial class PlaceholderView : UserControl
    {
        public PlaceholderView()
        {
            InitializeComponent();
        }

        public PlaceholderView(string title, string subtitle) : this()
        {
            TitleText.Text = title;
            SubText.Text = subtitle;
        }
    }
}
