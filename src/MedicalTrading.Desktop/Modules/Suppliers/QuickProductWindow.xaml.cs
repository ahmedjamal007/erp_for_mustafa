using System.Windows;

namespace MedicalTrading.Desktop.Modules.Suppliers;

public partial class QuickProductWindow : Window
{
    public QuickProductWindow(QuickProductViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.Completed += (_, _) => DialogResult = true;
        Loaded += async (_, _) =>
        {
            await viewModel.LoadAsync();
            NameBox.Focus();
        };
    }
}
