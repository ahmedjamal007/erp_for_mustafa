namespace MedicalTrading.Desktop.Modules.Sales;

/// <summary>
/// Requests to open a Sales page tab from anywhere (one per app). Plan 14: the "Return" button of the invoice window (opened from
/// POS, the invoices list or a customer statement) opens the Returns tab on that invoice. The main window of the signed-in session
/// sets the handler; a new sign-in replaces it, so an old window never keeps running.
/// </summary>
public sealed class SalesNavigation
{
    public Func<string, Task>? ReturnHandler { get; set; }

    public void RequestReturn(string invoiceNo) => _ = ReturnHandler?.Invoke(invoiceNo);
}
