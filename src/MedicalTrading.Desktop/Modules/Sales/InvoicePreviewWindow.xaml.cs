using System.Windows;
using System.Windows.Media.Imaging;

namespace MedicalTrading.Desktop.Modules.Sales;

/// <summary>The print preview: the PDF pages as images (always left-to-right paper; the content itself is right-to-left).</summary>
public partial class InvoicePreviewWindow : Window
{
    public InvoicePreviewWindow(IReadOnlyList<BitmapImage> pages, string title)
    {
        InitializeComponent();
        Title = title;
        PagesList.ItemsSource = pages;
    }
}
