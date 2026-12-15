using System.Windows;

namespace MedicalTrading.Desktop.Modules.Administration;

public partial class UsersView
{
    public UsersView()
    {
        InitializeComponent();
        DataContextChanged += (_, e) =>
        {
            if (e.NewValue is UsersViewModel vm)
                vm.ClearPasswordsRequested += (_, _) => { PasswordBox.Clear(); ConfirmBox.Clear(); };
        };
    }

    /// <summary>Password boxes cannot be bound (by design); their values go to the view model only when typed.</summary>
    private void OnPasswordChanged(object sender, RoutedEventArgs e)
    {
        if (DataContext is not UsersViewModel vm) return;
        vm.Password = PasswordBox.Password;
        vm.PasswordConfirm = ConfirmBox.Password;
    }
}
