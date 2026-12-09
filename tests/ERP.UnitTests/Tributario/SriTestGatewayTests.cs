using System.Net;
using System.Text;
using ERP.Tributario.Sri;

namespace ERP.UnitTests.Tributario;

public sealed class SriTestGatewayTests
{
    private const string AccessKey = "1234567890123456789012345678901234567890123456789";
    private const string XadesInvoice = """
        <factura xmlns:ds="http://www.w3.org/2000/09/xmldsig#" xmlns:xades="http://uri.etsi.org/01903/v1.3.2#">
          <infoTributaria><claveAcceso>1234567890123456789012345678901234567890123456789</claveAcceso></infoTributaria>
          <ds:Signature><ds:SignedInfo/><xades:SignedProperties/></ds:Signature>
        </factura>
        """;

    [Fact]
    public async Task Envia_documento_firmado_al_endpoint_de_certificacion_y_devuelve_recepcion()
    {
        var handler = new StubHandler("""
            <soap:Envelope xmlns:soap="http://schemas.xmlsoap.org/soap/envelope/">
              <soap:Body><r><RespuestaRecepcionComprobante><estado>RECIBIDA</estado><comprobantes/></RespuestaRecepcionComprobante></r></soap:Body>
            </soap:Envelope>
            """);
        var gateway = CreateGateway(handler);

        var result = await gateway.SendAsync(XadesInvoice, AccessKey, CancellationToken.None);

        Assert.Equal(SriEnvironment.Pruebas, gateway.Environment);
        Assert.Equal(ElectronicDocumentStatus.Recibido, result.Status);
        Assert.Equal(AccessKey, result.AccessKey);
        Assert.Contains("celcer.sri.gob.ec/comprobantes-electronicos-ws/RecepcionComprobantesOffline", handler.RequestUri);
        Assert.Contains(Convert.ToBase64String(Encoding.UTF8.GetBytes(XadesInvoice)), handler.RequestBody);
    }

    [Fact]
    public async Task Consulta_autorizacion_y_rechazo_con_detalles()
    {
        var handler = new StubHandler("""
            <root><RespuestaAutorizacionComprobante><autorizaciones><autorizacion>
              <estado>NO AUTORIZADO</estado><mensajes><mensaje><identificador>35</identificador><mensaje>Error</mensaje><tipo>ERROR</tipo></mensaje></mensajes>
            </autorizacion></autorizaciones></RespuestaAutorizacionComprobante></root>
            """);
        var gateway = CreateGateway(handler);

        var result = await gateway.GetAuthorizationAsync(AccessKey, CancellationToken.None);

        Assert.Equal(ElectronicDocumentStatus.Rechazado, result.Status);
        Assert.Equal("35", Assert.Single(result.Messages).Identifier);
        Assert.Contains("celcer.sri.gob.ec/comprobantes-electronicos-ws/AutorizacionComprobantesOffline", handler.RequestUri);
    }

    [Fact]
    public async Task Una_falla_de_red_en_recepcion_indica_consultar_antes_de_reenviar()
    {
        var handler = new StubHandler(new HttpRequestException("network failure"));
        var gateway = CreateGateway(handler);

        var exception = await Assert.ThrowsAsync<SriOutcomeUnknownException>(() =>
            gateway.SendAsync(XadesInvoice, AccessKey, CancellationToken.None));

        Assert.Equal(AccessKey, exception.AccessKey);
        Assert.Contains("antes de decidir otro envío", exception.Message);
        Assert.Equal(1, handler.RequestCount);
    }

    [Fact]
    public async Task No_envia_xml_sin_firma_XAdES_ni_claves_invalidas()
    {
        var handler = new StubHandler("<ok/>");
        var gateway = CreateGateway(handler);

        await Assert.ThrowsAsync<ArgumentException>(() =>
            gateway.SendAsync("<factura/>", AccessKey, CancellationToken.None));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            gateway.GetAuthorizationAsync("123", CancellationToken.None));
        Assert.Equal(0, handler.RequestCount);
    }

    [Fact]
    public async Task Bloquea_envio_hasta_configurar_verificador_criptografico()
    {
        var handler = new StubHandler("<ok/>");
        var gateway = new SriTestGateway(new HttpClient(handler), new SriSignatureVerificationUnavailable());

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            gateway.SendAsync(XadesInvoice, AccessKey, CancellationToken.None));

        Assert.Equal(0, handler.RequestCount);
    }

    private sealed class StubHandler(string responseXml) : HttpMessageHandler
    {
        public StubHandler(Exception exception) : this("<ok/>") => Exception = exception;

        public Exception? Exception { get; }
        public int RequestCount { get; private set; }
        public string RequestUri { get; private set; } = string.Empty;
        public string RequestBody { get; private set; } = string.Empty;

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            RequestCount++;
            RequestUri = request.RequestUri?.ToString() ?? string.Empty;
            RequestBody = await request.Content!.ReadAsStringAsync(cancellationToken);
            if (Exception is not null)
            {
                throw Exception;
            }

            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(responseXml, Encoding.UTF8, "text/xml"),
            };
        }
    }

    private static SriTestGateway CreateGateway(StubHandler handler) =>
        new(new HttpClient(handler), new AcceptTestSignatureVerifier());

    private sealed class AcceptTestSignatureVerifier : ISriElectronicSignatureVerifier
    {
        public Task<bool> VerifyXadesBesAsync(string signedXml, CancellationToken cancellationToken) =>
            Task.FromResult(true);
    }
}
