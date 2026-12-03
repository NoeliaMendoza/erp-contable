using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class SriAccessKeyGeneratorTests
{
    [Fact]
    public void Genera_clave_de_49_digitos_con_campos_y_modulo_11()
    {
        var generator = new SriAccessKeyGenerator(() => 12_345_678);
        var emitter = new EmitterReference(Guid.NewGuid(), Guid.NewGuid(), "1799999990001", "001", "002");

        var key = generator.Generate(emitter, ElectronicDocumentType.Factura,
            new DateOnly(2026, 12, 3), 42, SriEnvironment.Pruebas);

        Assert.Equal(49, key.Length);
        Assert.All(key, digit => Assert.InRange(digit, '0', '9'));
        Assert.StartsWith("031220260117999999900011001002000000042123456781", key, StringComparison.Ordinal);
        Assert.Equal(SriAccessKeyGenerator.CalculateVerifier(key[..48]), key[48]);
    }

    [Fact]
    public void Usa_el_digito_de_control_del_ejemplo_de_la_ficha_tecnica()
    {
        Assert.Equal('6', SriAccessKeyGenerator.CalculateVerifier("41261533".PadLeft(48, '0')));
    }

    [Fact]
    public void Rechaza_secuencial_o_datos_de_emisor_fuera_del_formato()
    {
        var generator = new SriAccessKeyGenerator(() => 0);
        var emitter = new EmitterReference(Guid.NewGuid(), Guid.NewGuid(), "123", "001", "001");

        Assert.Throws<ArgumentException>(() => generator.Generate(emitter, ElectronicDocumentType.Factura,
            DateOnly.FromDateTime(DateTime.UtcNow), 1, SriEnvironment.Pruebas));
        Assert.Throws<ArgumentOutOfRangeException>(() => generator.Generate(emitter with { Ruc = "1799999990001" },
            ElectronicDocumentType.Factura, DateOnly.FromDateTime(DateTime.UtcNow), 1_000_000_000, SriEnvironment.Pruebas));
    }
}
