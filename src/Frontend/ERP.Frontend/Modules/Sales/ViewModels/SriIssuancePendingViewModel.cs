using ERP.Frontend.Shared.Mvvm;

namespace ERP.Frontend.Modules.Sales.ViewModels;

/// <summary>La emisión segura requiere un endpoint de emisión y verificación de firma que aún no están disponibles.</summary>
public sealed class SriIssuancePendingViewModel : ViewModelBase
{
    public string Status => "Integración pendiente";
    public string Detail => "La emisión electrónica no está habilitada desde esta interfaz. El backend no expone todavía un flujo de emisión verificable con firma configurada. Producción permanece deshabilitada.";
    public IReadOnlyList<string> Requirements { get; } =
    [
        "API de emisión y consulta por clave de acceso disponible.",
        "Verificación de firma y certificado vigente por empresa.",
        "Validación documentada de XSD y endpoints oficiales vigentes.",
        "Entorno de pruebas configurado antes de habilitar producción.",
    ];
}
