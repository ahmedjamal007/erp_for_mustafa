using System.Windows.Input;

namespace MedicalTrading.Desktop.Modules.Sales;

public partial class PendingInvoicesView
{
    public PendingInvoicesView() => InitializeComponent();

    private void OnDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DataContext is PendingInvoicesViewModel model && model.EditCommand.CanExecute(null)) model.EditCommand.Execute(null);
    }
}
