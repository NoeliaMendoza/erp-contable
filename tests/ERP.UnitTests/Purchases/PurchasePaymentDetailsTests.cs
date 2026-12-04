using ERP.BuildingBlocks.Domain;
using ERP.Modules.Purchases.Models;

namespace ERP.UnitTests.Purchases;

public sealed class PurchasePaymentDetailsTests
{
    [Theory]
    [InlineData(null, null, "Cash", null)]
    [InlineData("Cash", "   ", "Cash", null)]
    [InlineData(" cash ", " Recibo 42 ", "Cash", "Recibo 42")]
    [InlineData(" banktransfer ", " TR-001 ", "BankTransfer", "TR-001")]
    public void Normaliza_el_medio_y_conserva_la_referencia(string? method, string? reference,
        string expectedMethod, string? expectedReference)
    {
        Guid? bankId = expectedMethod == "BankTransfer" ? Guid.NewGuid() : null;
        var details = PurchasePaymentDetails.Parse(method, reference, bankId);

        Assert.Equal(expectedMethod, details.Method.ToString());
        Assert.Equal(expectedReference, details.Reference);
        Assert.Equal(bankId, details.BankAccountId);
    }

    [Theory]
    [InlineData("1", null, "purchase_payment_method_invalid")]
    [InlineData("", null, "purchase_payment_method_invalid")]
    [InlineData("BankTransfer", " ", "purchase_payment_reference_required")]
    [InlineData("BankTransfer", "TR\n001", "purchase_payment_reference_invalid")]
    public void Rechaza_medios_o_referencias_invalidos(string method, string? reference, string code)
    {
        var error = Assert.Throws<DomainException>(() => PurchasePaymentDetails.Parse(method, reference));

        Assert.Equal(code, error.Code);
    }

    [Fact]
    public void Rechaza_referencias_que_exceden_el_limite()
    {
        var reference = new string('A', PurchasePaymentDetails.ReferenceMaxLength + 1);
        var error = Assert.Throws<DomainException>(() => PurchasePaymentDetails.Parse("Cash", reference));

        Assert.Equal("purchase_payment_reference_invalid", error.Code);
    }

    [Fact]
    public void La_transferencia_requiere_banco_y_el_efectivo_usa_caja()
    {
        var missingBank = Assert.Throws<DomainException>(() => PurchasePaymentDetails.Parse("BankTransfer", "TR-001"));
        var cashWithBank = Assert.Throws<DomainException>(() => PurchasePaymentDetails.Parse("Cash", null, Guid.NewGuid()));
        Assert.Equal("purchase_payment_bank_required", missingBank.Code);
        Assert.Equal("purchase_payment_bank_not_allowed", cashWithBank.Code);
    }
}
