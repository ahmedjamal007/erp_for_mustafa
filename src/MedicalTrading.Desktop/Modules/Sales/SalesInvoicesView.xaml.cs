using System.Windows.Input;

namespace MedicalTrading.Desktop.Modules.Sales;

public partial class SalesInvoicesView
{
    public SalesInvoicesView() => InitializeComponent();

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is SalesInvoicesViewModel model && model.OpenCommand.CanExecute(null)) model.OpenCommand.Execute(null);
    }
}
