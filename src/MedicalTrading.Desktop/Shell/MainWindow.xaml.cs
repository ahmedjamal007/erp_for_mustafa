using System.Windows;

namespace MedicalTrading.Desktop.Shell;

public partial class MainWindow : Window
{
    public MainWindow(MainViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        Closed += (_, _) => viewModel.Dispose();
        Loaded += async (_, _) => await viewModel.OnShownAsync();
        viewModel.NotificationsArrived += (_, rows) => ShowArrived(rows);
    }

    public MainViewModel ViewModel { get; }

    /// <summary>Pop-up for new notifications (plan 07 §6); the taskbar button flashes when the window is not in front.</summary>
    private void ShowArrived(IReadOnlyList<NotificationRow> rows)
    {
        var newest = rows[0];
        var title = rows.Count == 1 ? newest.Title : string.Format(System.Globalization.CultureInfo.CurrentCulture,
            (string)FindResource("Notif.ManyNew"), rows.Count);
        var body = rows.Count == 1 ? newest.Body : newest.Title;
        ToastWindow.Show(title, body, () =>
        {
            if (WindowState == WindowState.Minimized) WindowState = WindowState.Maximized;
            Activate();
            if (rows.Count == 1) _ = ViewModel.Notifications.OpenAsync(newest);
            else ViewModel.Notifications.IsOpen = true;
        });
        if (!IsActive) TaskbarFlash.Flash(this);
        RingBell();
    }

    /// <summary>The bell swings for a moment when something new arrives.</summary>
    private void RingBell()
    {
        var swing = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames { Duration = TimeSpan.FromMilliseconds(900) };
        double[] angles = [0, -22, 18, -14, 10, -6, 3, 0];
        for (var i = 0; i < angles.Length; i++)
            swing.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(angles[i],
                System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(i * 900.0 / (angles.Length - 1)))));
        if (BellIcon.RenderTransform is System.Windows.Media.RotateTransform rotate)
            rotate.BeginAnimation(System.Windows.Media.RotateTransform.AngleProperty, swing);
    }
}
