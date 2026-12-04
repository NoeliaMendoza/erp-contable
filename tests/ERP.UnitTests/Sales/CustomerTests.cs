using ERP.BuildingBlocks.Domain;
using ERP.Modules.Sales.Models;
using ERP.Tributario.Identification;

namespace ERP.UnitTests.Sales;

public sealed class CustomerTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTimeOffset Now = new(2026, 11, 20, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Cliente_se_crea_con_documento_normalizado()
    {
        var customer = Customer.Create(Guid.NewGuid(), Tenant,
            new CustomerData(EcuadorIdentificationCatalog.CedulaCode, " 1710034065 ", "  Cliente Demo  ",
                "  cliente@demo.local ", " 0991234567 ", " Quito "),
            Now, null);

        Assert.Equal(Tenant, customer.TenantId);
        Assert.Equal("1710034065", customer.IdentificationNumber);
        Assert.Equal("Cliente Demo", customer.Name);
        Assert.Equal("cliente@demo.local", customer.Email);
        Assert.True(customer.IsActive);
    }

    [Theory]
    [InlineData(EcuadorIdentificationCatalog.RucCode, "1799999990001", true)]
    [InlineData(EcuadorIdentificationCatalog.RucCode, "17999", false)]
    [InlineData(EcuadorIdentificationCatalog.CedulaCode, "1710034065", true)]
    [InlineData(EcuadorIdentificationCatalog.CedulaCode, "171003406A", false)]
    [InlineData(EcuadorIdentificationCatalog.PassportCode, " X-PASS-1 ", true)]
    [InlineData(EcuadorIdentificationCatalog.FinalConsumerCode, "9999999999999", true)]
    [InlineData(EcuadorIdentificationCatalog.ForeignIdentificationCode, "AB-123", true)]
    public void Numero_se_valida_por_tipo(string type, string number, bool valid)
    {
        if (valid)
        {
            Assert.True(EcuadorIdentificationCatalog.Validate(type, number, EcuadorIdentificationSubject.Customer).IsValid);
        }
        else
        {
            Assert.Throws<DomainException>(() =>
                Customer.Create(Guid.NewGuid(), Tenant,
                    new CustomerData(type, number, "Cliente", null, null, null), Now, null));
        }
    }

    [Fact]
    public void Baja_logica_conserva_auditoria()
    {
        var creator = Guid.NewGuid();
        var editor = Guid.NewGuid();
        var customer = Customer.Create(Guid.NewGuid(), Tenant,
            new CustomerData(EcuadorIdentificationCatalog.PassportCode, "PA123", "Pasajero", null, null, null),
            Now, creator);

        customer.SetActive(false, Now.AddHours(1), editor);

        Assert.False(customer.IsActive);
        Assert.Equal(creator, customer.CreatedBy);
        Assert.Equal(editor, customer.UpdatedBy);
        Assert.Equal(Now.AddHours(1), customer.UpdatedAtUtc);
    }

    [Fact]
    public void Identificacion_del_exterior_respetala_longitud_maxima_del_modelo_de_clientes()
    {
        Assert.Throws<DomainException>(() => Customer.Create(Guid.NewGuid(), Tenant,
            new CustomerData(EcuadorIdentificationCatalog.ForeignIdentificationCode,
                new string('A', Customer.IdentificationNumberMaxLength + 1), "Cliente", null, null, null), Now, null));
    }
}
