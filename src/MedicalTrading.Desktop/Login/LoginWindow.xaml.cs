using System.Windows;
using Microsoft.Extensions.DependencyInjection;

namespace MedicalTrading.Desktop.Login;

public partial class LoginWindow : Window
{
    private readonly IServiceProvider _services;
    private readonly LoginViewModel _viewModel;

    public LoginWindow(LoginViewModel viewModel, IServiceProvider services)
    {
        InitializeComponent();
        _services = services;
        _viewModel = viewModel;
        DataContext = viewModel;
        viewModel.LoginSucceeded += (_, _) => DialogResult = true;
        Loaded += (_, _) =>
        {
            if (string.IsNullOrEmpty(viewModel.UserName)) UserNameBox.Focus();
            else PasswordBox.Focus();
        };
    }

    private void OnPasswordChanged(object sender, RoutedEventArgs e) => _viewModel.Password = PasswordBox.Password;

    private void OnServerSettings(object sender, RoutedEventArgs e)
    {
        var dialog = _services.GetRequiredService<ServerSettingsWindow>();
        dialog.Owner = this;
        dialog.ShowDialog();
        _viewModel.RefreshServerAddress();
    }
}
