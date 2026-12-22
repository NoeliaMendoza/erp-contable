using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Validators;
using FluentValidation.Results;

namespace ERP.UnitTests.Platform;

/// <summary>Los mensajes de validación llegan a la pantalla: deben estar en español y sin nombres internos de campos.</summary>
public sealed class PlatformValidationMessagesTests
{
    private static readonly string[] InternalNames =
    [
        "'Amount'", "'Quantity'", "'Support Reference'", "'Employee Id'", "'Concept Id'", "'Code'", "'Name'",
        "'Legal Name'", "'Ruc'", "'Description'", "'Full Name'", "'Monthly Salary'",
    ];

    [Fact]
    public void Novedad_invalida_explica_cada_campo_en_espanol()
    {
        var result = new CreatePayrollNoveltyRequestValidator().Validate(
            new CreatePayrollNoveltyRequest(Guid.Empty, Guid.Empty, 2026, 12, 0m, -5m, string.Empty));

        AssertReadable(result);
        Assert.Contains(result.Errors, e => e.ErrorMessage == "Seleccione el empleado.");
        Assert.Contains(result.Errors, e => e.ErrorMessage == "Seleccione el concepto.");
        Assert.Contains(result.Errors, e => e.ErrorMessage.StartsWith("La cantidad debe ser mayor que 0", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.ErrorMessage.StartsWith("El importe debe ser mayor que 0", StringComparison.Ordinal));
        Assert.Contains(result.Errors, e => e.ErrorMessage.StartsWith("Indique el documento de respaldo", StringComparison.Ordinal));
    }

    [Fact]
    public void Sucursal_y_empleado_vacios_usan_nombres_de_campo_en_espanol()
    {
        var branch = new CreateBranchRequestValidator().Validate(new CreateBranchRequest(string.Empty, string.Empty, null, null));
        var employee = new SavePayrollEmployeeRequestValidator().Validate(
            new SavePayrollEmployeeRequest(string.Empty, string.Empty, string.Empty, new DateOnly(2026, 1, 1), null, 0m));

        AssertReadable(branch);
        AssertReadable(employee);
        Assert.Contains(branch.Errors, e => e.ErrorMessage.Contains("'Código'", StringComparison.Ordinal));
        Assert.Contains(branch.Errors, e => e.ErrorMessage.Contains("'Nombre'", StringComparison.Ordinal));
        Assert.Contains(employee.Errors, e => e.ErrorMessage.Contains("'Identificación'", StringComparison.Ordinal));
        Assert.Contains(employee.Errors, e => e.ErrorMessage.StartsWith("El sueldo mensual debe ser mayor que 0", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("123", "El RUC debe tener exactamente 13 dígitos.")]
    [InlineData("9990000000001", "Código de provincia inválido en el RUC.")]
    public void Ruc_invalido_dice_como_corregirlo(string ruc, string expected)
    {
        var result = new UpdateTaxpayerRequestValidator().Validate(
            new UpdateTaxpayerRequest(ruc, string.Empty, null, true, false, null, null));

        AssertReadable(result);
        Assert.Contains(result.Errors, e => e.ErrorMessage == expected);
        Assert.Contains(result.Errors, e => e.ErrorMessage.Contains("'Razón social'", StringComparison.Ordinal));
    }

    [Fact]
    public void Codigo_de_establecimiento_explica_el_formato()
    {
        var result = new CreateEstablishmentRequestValidator().Validate(
            new CreateEstablishmentRequest(Guid.Empty, null, "000", "Matriz", null));

        AssertReadable(result);
        Assert.Contains(result.Errors, e => e.ErrorMessage == "Seleccione el contribuyente.");
        Assert.Contains(result.Errors, e => e.ErrorMessage.StartsWith("El código del establecimiento debe tener 3 dígitos", StringComparison.Ordinal));
    }

    private static void AssertReadable(ValidationResult result)
    {
        Assert.False(result.IsValid);
        foreach (var error in result.Errors)
        {
            Assert.DoesNotContain(InternalNames, name => error.ErrorMessage.Contains(name, StringComparison.Ordinal));
        }
    }
}
