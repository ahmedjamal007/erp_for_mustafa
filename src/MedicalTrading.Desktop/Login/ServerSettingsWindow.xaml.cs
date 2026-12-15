using System.Windows;

namespace MedicalTrading.Desktop.Login;

public partial class ServerSettingsWindow : Window
{
    public ServerSettingsWindow(ServerSettingsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Closed += (_, _) => Close();
    }
}
