using System.Windows;

namespace MedicalTrading.Desktop.Modules.Sales;

public partial class InvoiceWindow : Window
{
    public InvoiceWindow(InvoiceDetailsViewModel viewModel)
    {
        InitializeComponent();
        DataContext = viewModel;
        viewModel.CloseRequested += (_, _) => Close();
    }
}
