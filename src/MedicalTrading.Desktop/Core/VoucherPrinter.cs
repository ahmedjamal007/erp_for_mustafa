using System.Globalization;
using System.IO;
using System.Net;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media.Imaging;
using MedicalTrading.ApiClient.Http;
using MedicalTrading.Contracts.Suppliers;
using MedicalTrading.Desktop.Modules.Sales;
using MedicalTrading.Reporting.Pdf;

namespace MedicalTrading.Desktop.Core;

/// <summary>
/// Preview, print and PDF of سند قبض / سند صرف (plan 11 P15). The preview is not counted; a print or a PDF is, and later ones are
/// marked «نسخة» by the server.
/// </summary>
public sealed class VoucherPrinter(IVoucherPdf pdf, LocalizationService loc, Dialogs dialogs)
{
    public async Task PreviewAsync(Func<Task<VoucherPrintDto>> load)
    {
        await GuardAsync(async () =>
        {
            var model = await load();
            var pages = await Task.Run(() => pdf.Pages(model, 110));
            var window = new InvoicePreviewWindow([.. pages.Select(ToImage)], string.Format(CultureInfo.CurrentCulture, loc["Pay.PreviewTitle"], model.Number))
            {
                Owner = ActiveWindow(),
            };
            window.ShowDialog();
        });
    }

    public Task PrintAsync(Func<Task<VoucherPrintDto>> load) => GuardAsync(async () =>
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;
        var model = await load();
        var pages = await Task.Run(() => pdf.Pages(model, 200));
        var document = new FixedDocument();
        var size = new Size(dialog.PrintableAreaWidth > 0 ? dialog.PrintableAreaWidth : 559.4, dialog.PrintableAreaHeight > 0 ? dialog.PrintableAreaHeight : 793.7);
        document.DocumentPaginator.PageSize = size;
        foreach (var png in pages)
        {
            var page = new FixedPage { Width = size.Width, Height = size.Height };
            page.Children.Add(new Image { Source = ToImage(png), Width = size.Width, Height = size.Height, Stretch = System.Windows.Media.Stretch.Uniform });
            var content = new PageContent();
            ((System.Windows.Markup.IAddChild)content).AddChild(page);
            document.Pages.Add(content);
        }
        dialog.PrintDocument(document.DocumentPaginator, model.Number);
    });

    public Task SavePdfAsync(Func<Task<VoucherPrintDto>> load, string number) => GuardAsync(async () =>
    {
        var path = dialogs.SaveFile(loc["Common.PdfFilter"], number + ".pdf");
        if (path is null) return;
        var model = await load();
        var bytes = await Task.Run(() => pdf.Pdf(model));
        await File.WriteAllBytesAsync(path, bytes);
    });

    /// <summary>
    /// Clears a cheque: first without confirming; when the server says it needs a confirmation (a cheque dated after today, or an
    /// account going below zero) the user is asked, then it is sent again confirmed.
    /// </summary>
    public static async Task<bool> WithConfirmationAsync(Func<bool, Task> call, Dialogs dialogs, LocalizationService loc)
    {
        try
        {
            await call(false);
            return true;
        }
        catch (ApiException ex) when (ex.StatusCode == HttpStatusCode.UnprocessableEntity && ex.Message.Contains("Confirm", StringComparison.Ordinal))
        {
            if (!dialogs.Confirm(ex.Message + Environment.NewLine + Environment.NewLine + loc["Tre.ConfirmAnyway"])) return false;
            await call(true);
            return true;
        }
    }

    private async Task GuardAsync(Func<Task> action)
    {
        try { await action(); }
        catch (ApiConnectionException ex) { dialogs.Error(string.Format(CultureInfo.CurrentCulture, loc["Error.Connection"], ex.Server)); }
        catch (ApiException ex) { dialogs.Error(ex.Message); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { dialogs.Error(ex.Message); }
    }

    private static Window? ActiveWindow() =>
        Application.Current?.Windows.OfType<Window>().LastOrDefault(w => w.IsActive) ?? Application.Current?.MainWindow;

    internal static BitmapImage ToImage(byte[] png)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.StreamSource = new MemoryStream(png);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
