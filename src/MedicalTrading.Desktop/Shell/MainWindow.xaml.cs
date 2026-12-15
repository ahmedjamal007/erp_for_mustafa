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
    }

    public MainViewModel ViewModel { get; }
}
