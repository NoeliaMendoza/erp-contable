using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class AtsPurchaseDocumentCatalogTests
{
    [Theory]
    [InlineData("01", "06", 2026, 12, 5)]
    [InlineData("02", "07", 2026, 12, 5)]
    [InlineData("04", "00", 2015, 2, 28)]
    [InlineData("01", "15", 2020, 6, 1)]
    public void Acepta_pares_compatibles_y_vigentes(string type, string support, int year, int month, int day) =>
        Assert.Empty(AtsPurchaseDocumentCatalog.Validate(type, support, new DateOnly(year, month, day)));

    [Theory]
    [InlineData("02", "06", 2026, 12, 5, "ats_purchase_support_incompatible")]
    [InlineData("03", "00", 2015, 2, 28, "ats_purchase_support_incompatible")]
    [InlineData("04", "00", 2015, 3, 1, "ats_purchase_support_outside_validity")]
    [InlineData("01", "15", 2020, 5, 31, "ats_purchase_support_outside_validity")]
    [InlineData("01", "14", 2017, 12, 31, "ats_purchase_support_outside_validity")]
    [InlineData("07", "06", 2026, 12, 5, "ats_purchase_document_type_unsupported")]
    [InlineData("01", "99", 2026, 12, 5, "ats_purchase_support_unsupported")]
    public void Explica_por_que_el_par_no_se_puede_exportar(string type, string support, int year, int month, int day, string issue) =>
        Assert.Equal(issue, Assert.Single(AtsPurchaseDocumentCatalog.Validate(type, support, new DateOnly(year, month, day))).Code);

    [Fact]
    public void Detecta_cada_codigo_obligatorio_ausente()
    {
        var issues = AtsPurchaseDocumentCatalog.Validate(null, null, new DateOnly(2026, 12, 5));
        Assert.Equal(["ats_purchase_document_type_missing", "ats_purchase_support_missing"], issues.Select(row => row.Code));
    }
}
