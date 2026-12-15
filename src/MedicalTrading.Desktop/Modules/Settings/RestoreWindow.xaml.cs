using System.Windows;

namespace MedicalTrading.Desktop.Modules.Settings;

public partial class RestoreWindow : Window
{
    public RestoreWindow(RestoreViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        viewModel.Completed += (_, started) => DialogResult = started;
        Loaded += async (_, _) => await viewModel.LoadAsync();
    }

    public RestoreViewModel ViewModel { get; }
}
