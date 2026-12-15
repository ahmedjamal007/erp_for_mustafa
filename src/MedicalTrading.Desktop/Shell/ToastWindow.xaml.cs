using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;

namespace MedicalTrading.Desktop.Shell;

/// <summary>A small pop-up in the corner of the screen for new notifications; also shown when the app is minimised.</summary>
public partial class ToastWindow : Window
{
    private static ToastWindow? s_current;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(7) };

    private ToastWindow(string title, string body, Action onClick)
    {
        InitializeComponent();
        TitleText.Text = title;
        BodyText.Text = body;
        MouseLeftButtonUp += (_, e) =>
        {
            if (e.OriginalSource is not System.Windows.Controls.Primitives.ButtonBase) { Close(); onClick(); }
        };
        MouseEnter += (_, _) => _timer.Stop();
        MouseLeave += (_, _) => _timer.Start();
        _timer.Tick += (_, _) => Close();
        Loaded += (_, _) =>
        {
            var area = SystemParameters.WorkArea;
            Left = area.Right - ActualWidth - 8;
            Top = area.Bottom - ActualHeight - 8;
            _timer.Start();
        };
        Closed += (_, _) => _timer.Stop();
    }

    /// <summary>Shows one pop-up (a newer one replaces the previous).</summary>
    public static void Show(string title, string body, Action onClick)
    {
        s_current?.Close();
        s_current = new ToastWindow(title, body, onClick);
        s_current.Show();
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        e.Handled = true;
    }
}
