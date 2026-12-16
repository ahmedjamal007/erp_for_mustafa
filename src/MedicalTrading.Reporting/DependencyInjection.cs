using MedicalTrading.Reporting.Excel;
using Microsoft.Extensions.DependencyInjection;

namespace MedicalTrading.Reporting;

public static class DependencyInjection
{
    public static IServiceCollection AddReporting(this IServiceCollection services)
    {
        services.AddSingleton<IExcelExporter, ExcelExporter>();
        services.AddSingleton<Pdf.IInvoicePdf, Pdf.InvoicePdf>();
        return services;
    }
}
