using System.Windows;

namespace MedicalTrading.Desktop.Login;

public partial class ChangePasswordWindow : Window
{
    public ChangePasswordWindow(ChangePasswordViewModel viewModel)
    {
        InitializeComponent();
        ViewModel = viewModel;
        DataContext = viewModel;
        viewModel.Completed += (_, changed) => DialogResult = changed;
        Loaded += (_, _) => CurrentBox.Focus();
    }

    public ChangePasswordViewModel ViewModel { get; }

    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        ViewModel.CurrentPassword = CurrentBox.Password;
        ViewModel.NewPassword = NewBox.Password;
        ViewModel.ConfirmPassword = ConfirmBox.Password;
    }
}
