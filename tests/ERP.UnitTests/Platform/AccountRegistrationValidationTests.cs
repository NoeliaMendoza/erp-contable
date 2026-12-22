using ERP.BuildingBlocks.Domain;
using ERP.Modules.Platform.Services;

namespace ERP.UnitTests.Platform;

/// <summary>El registro de cuenta revisa cada dato antes de crear nada y explica cómo corregirlo.</summary>
public sealed class AccountRegistrationValidationTests
{
    private static AccountRegistration Valid(
        string? name = "Rosa Andrade", string? email = "Rosa@Espiga.EC ", string? password = "Emprende2026",
        string? company = " Panadería La Espiga ", string? ruc = "1710034065001", string? city = null) =>
        new(name, email, password, company, ruc, city);

    [Fact]
    public void Datos_correctos_se_normalizan()
    {
        var (name, email, password, company, ruc, city) = AccountRegistrationService.Validate(Valid(ruc: "1710034065-001"));

        Assert.Equal("Rosa Andrade", name);
        Assert.Equal("rosa@espiga.ec", email);
        Assert.Equal("Emprende2026", password);
        Assert.Equal("Panadería La Espiga", company);
        Assert.Equal("1710034065001", ruc);
        Assert.Equal("Santo Domingo", city);
        Assert.Equal("Quito", AccountRegistrationService.Validate(Valid(city: " Quito ")).City);
    }

    [Theory]
    [InlineData("name", "name_invalid")]
    [InlineData("email", "email_invalid")]
    [InlineData("email2", "email_invalid")]
    [InlineData("password", "password_weak")]
    [InlineData("company", "company_invalid")]
    [InlineData("ruc", "ruc_invalid")]
    [InlineData("city", "city_invalid")]
    public void Dato_incorrecto_se_rechaza_con_su_codigo(string field, string code)
    {
        var input = field switch
        {
            "name" => Valid(name: "Al"),
            "email" => Valid(email: "rosa"),
            "email2" => Valid(email: "rosa@espiga"),
            "password" => Valid(password: "corta"),
            "company" => Valid(company: null),
            "ruc" => Valid(ruc: "1234567890001"),
            _ => Valid(city: new string('x', 81)),
        };

        var error = Assert.Throws<DomainException>(() => AccountRegistrationService.Validate(input));
        Assert.Equal(code, error.Code);
        Assert.False(string.IsNullOrWhiteSpace(error.Message));
    }

    [Fact]
    public void Toda_empresa_nueva_tiene_los_modulos_principales()
    {
        Assert.Contains("accounting", AccountRegistrationService.Features);
        Assert.Contains("sales", AccountRegistrationService.Features);
        Assert.Contains("inventory", AccountRegistrationService.Features);
    }
}
