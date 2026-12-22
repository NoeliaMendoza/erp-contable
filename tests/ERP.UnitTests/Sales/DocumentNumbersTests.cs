using ERP.BuildingBlocks.Domain;

namespace ERP.UnitTests.Sales;

/// <summary>Numeración interna correlativa de ventas y compras por empresa.</summary>
public sealed class DocumentNumbersTests
{
    [Theory]
    [InlineData("V-", null, "V-000001")]
    [InlineData("V-", "V-000001", "V-000002")]
    [InlineData("C-", "C-000099", "C-000100")]
    [InlineData("C-", "C-123455", "C-123456")]
    public void Next_returns_the_following_number(string prefix, string? last, string expected) =>
        Assert.Equal(expected, DocumentNumbers.Next(prefix, last));

    [Fact]
    public void Next_rejects_the_last_possible_number()
    {
        var error = Assert.Throws<DomainException>(() => DocumentNumbers.Next(DocumentNumbers.SalePrefix, "V-999999"));
        Assert.Equal("document_number_exhausted", error.Code);
    }

    [Theory]
    [InlineData("C-000001")]
    [InlineData("V-00001")]
    [InlineData("V-00000A")]
    [InlineData("V--00001")]
    public void Next_rejects_a_number_with_another_format(string last) =>
        Assert.Throws<ArgumentException>(() => DocumentNumbers.Next(DocumentNumbers.SalePrefix, last));
}
