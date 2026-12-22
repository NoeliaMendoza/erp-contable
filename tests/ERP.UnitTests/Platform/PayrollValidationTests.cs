using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Validators;

namespace ERP.UnitTests.Platform;

public sealed class PayrollValidationTests
{
    [Fact]
    public void Rechaza_cedula_de_empleado_con_digito_verificador_invalido()
    {
        var validator = new SavePayrollEmployeeRequestValidator();
        var request = new SavePayrollEmployeeRequest("1712345674", "Empleado Ficticio", "Asistente",
            new DateOnly(2026, 1, 1), null, 850m);

        var result = validator.Validate(request);

        Assert.Contains(result.Errors, error => error.PropertyName == nameof(request.Identification));
    }

    [Fact]
    public void Acepta_cedula_de_empleado_con_digito_verificador_valido()
    {
        var validator = new SavePayrollEmployeeRequestValidator();
        var request = new SavePayrollEmployeeRequest("1712345675", "Empleado Ficticio", "Asistente",
            new DateOnly(2026, 1, 1), null, 850m);

        var result = validator.Validate(request);

        Assert.DoesNotContain(result.Errors, error => error.PropertyName == nameof(request.Identification));
    }
}
