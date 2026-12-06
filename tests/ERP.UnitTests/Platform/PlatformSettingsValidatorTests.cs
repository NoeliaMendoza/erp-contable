using ERP.Modules.Platform.Dtos;
using ERP.Modules.Platform.Validators;

namespace ERP.UnitTests.Platform;

public sealed class PlatformSettingsValidatorTests
{
    [Fact]
    public void Configuracion_de_empresa_exige_nombre_y_limita_su_longitud()
    {
        var validator = new UpdateTenantSettingsRequestValidator();

        Assert.True(validator.Validate(new UpdateTenantSettingsRequest("Empresa Andina")).IsValid);
        Assert.False(validator.Validate(new UpdateTenantSettingsRequest(" ")).IsValid);
        Assert.False(validator.Validate(new UpdateTenantSettingsRequest(new string('x', 201))).IsValid);
    }

    [Fact]
    public void Contribuyente_valida_identificacion_nombres_y_codigos_tributarios()
    {
        var validator = new UpdateTaxpayerRequestValidator();
        var valid = new UpdateTaxpayerRequest("0102030400001", "Persona demo", "Comercial", false, false, null, "GENERAL_1");

        Assert.True(validator.Validate(valid).IsValid);
        Assert.False(validator.Validate(valid with { Ruc = "123" }).IsValid);
        Assert.False(validator.Validate(valid with { LegalName = "" }).IsValid);
        Assert.False(validator.Validate(valid with { TradeName = new string('x', 301) }).IsValid);
        Assert.False(validator.Validate(valid with { SpecialTaxpayerResolution = new string('x', 51) }).IsValid);
        Assert.False(validator.Validate(valid with { TaxRegimeCode = "RÉGIMEN!" }).IsValid);
    }

    [Fact]
    public void Establecimientos_y_puntos_validan_nombre_descripcion_y_direccion()
    {
        var establishmentId = Guid.NewGuid();
        var taxpayerId = Guid.NewGuid();
        var updateEstablishment = new UpdateEstablishmentRequest(null, "Matriz", "Centro", true);
        var updatePoint = new UpdateEmissionPointRequest("Caja principal", true);
        var createEstablishment = new CreateEstablishmentRequest(taxpayerId, null, "001", "Matriz", "Centro");
        var createPoint = new CreateEmissionPointRequest(establishmentId, "001", "Caja principal");

        Assert.True(new UpdateEstablishmentRequestValidator().Validate(updateEstablishment).IsValid);
        Assert.False(new UpdateEstablishmentRequestValidator().Validate(updateEstablishment with { Name = "" }).IsValid);
        Assert.False(new UpdateEstablishmentRequestValidator().Validate(updateEstablishment with { Address = new string('x', 301) }).IsValid);
        Assert.True(new UpdateEmissionPointRequestValidator().Validate(updatePoint).IsValid);
        Assert.False(new UpdateEmissionPointRequestValidator().Validate(updatePoint with { Description = "" }).IsValid);
        Assert.False(new UpdateEmissionPointRequestValidator().Validate(updatePoint with { Description = new string('x', 201) }).IsValid);
        Assert.True(new CreateEstablishmentRequestValidator().Validate(createEstablishment).IsValid);
        Assert.False(new CreateEstablishmentRequestValidator().Validate(createEstablishment with { TaxpayerId = Guid.Empty }).IsValid);
        Assert.False(new CreateEstablishmentRequestValidator().Validate(createEstablishment with { Code = "000" }).IsValid);
        Assert.False(new CreateEstablishmentRequestValidator().Validate(createEstablishment with { Code = "1A2" }).IsValid);
        Assert.True(new CreateEmissionPointRequestValidator().Validate(createPoint).IsValid);
        Assert.False(new CreateEmissionPointRequestValidator().Validate(createPoint with { EstablishmentId = Guid.Empty }).IsValid);
        Assert.False(new CreateEmissionPointRequestValidator().Validate(createPoint with { Code = "000" }).IsValid);
        Assert.False(new CreateEmissionPointRequestValidator().Validate(createPoint with { Code = "01" }).IsValid);
    }
}
