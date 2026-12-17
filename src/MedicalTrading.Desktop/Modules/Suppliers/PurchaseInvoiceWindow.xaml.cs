namespace MedicalTrading.Desktop.Modules.Suppliers;

/// <summary>The purchase invoice editor (DataContext: <see cref="PurchaseInvoiceEditorViewModel"/>).</summary>
public partial class PurchaseInvoiceWindow
{
    public PurchaseInvoiceWindow(PurchaseInvoiceEditorViewModel model)
    {
        InitializeComponent();
        DataContext = model;
    }
}
