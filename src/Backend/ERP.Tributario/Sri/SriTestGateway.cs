using System.Globalization;
using System.Net;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ERP.Tributario.Sri;

/// <summary>
/// SOAP client for the SRI certification environment only. A transport failure during reception is
/// ambiguous: callers must query authorization by access key before deciding whether to resend.
/// </summary>
public sealed class SriTestGateway(HttpClient httpClient, ISriElectronicSignatureVerifier signatureVerifier) : ISriGateway
{
    private static readonly Uri ReceptionEndpoint = new(
        "https://celcer.sri.gob.ec/comprobantes-electronicos-ws/RecepcionComprobantesOffline");
    private static readonly Uri AuthorizationEndpoint = new(
        "https://celcer.sri.gob.ec/comprobantes-electronicos-ws/AutorizacionComprobantesOffline");
    // S5332 exception: these HTTP URIs are XML namespace identifiers from SOAP/XAdES standards, not network targets.
    // The only request destinations are the HTTPS endpoints above.
#pragma warning disable S5332
    private static readonly XNamespace Soap = "http://schemas.xmlsoap.org/soap/envelope/";
    private static readonly XNamespace Reception = "http://ec.gob.sri.ws.recepcion";
    private static readonly XNamespace Authorization = "http://ec.gob.sri.ws.autorizacion";
#pragma warning restore S5332

    public SriEnvironment Environment => SriEnvironment.Pruebas;

    public async Task<SriReceptionResult> SendAsync(string signedXml, string accessKey,
        CancellationToken cancellationToken)
    {
        ValidateAccessKey(accessKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(signedXml);
        EnsureSriSignature(signedXml);
        if (!await signatureVerifier.VerifyXadesBesAsync(signedXml, cancellationToken))
        {
            throw new ArgumentException("La firma XAdES-BES no pudo verificarse; no se transmitió el comprobante.", nameof(signedXml));
        }

        var payload = Encoding.UTF8.GetBytes(signedXml);
        var request = Envelope(new XElement(Reception + "validarComprobante",
            new XElement("xml", Convert.ToBase64String(payload))));
        var response = await PostAsync(ReceptionEndpoint, request, accessKey, cancellationToken);
        try
        {
            var root = response.Descendants().FirstOrDefault(element => element.Name.LocalName == "RespuestaRecepcionComprobante")
                ?? throw new SriProtocolException("La respuesta de recepción no contiene el resultado esperado.");
            var returnedKey = ChildValue(root, "claveAcceso");
            if (returnedKey.Length > 0 && !string.Equals(returnedKey, accessKey, StringComparison.Ordinal))
            {
                throw new SriProtocolException("La recepción del SRI corresponde a otra clave de acceso.");
            }
            var statusText = ChildValue(root, "estado");
            var status = statusText switch
            {
                "RECIBIDA" => ElectronicDocumentStatus.Recibido,
                "DEVUELTA" => ElectronicDocumentStatus.Devuelto,
                _ => throw new SriProtocolException("El SRI devolvió un estado de recepción desconocido."),
            };

            return new SriReceptionResult(accessKey, status, ParseMessages(root), Guid.NewGuid().ToString("N"));
        }
        catch (SriProtocolException)
        {
            throw new SriOutcomeUnknownException(accessKey);
        }
    }

    public async Task<SriAuthorizationResult> GetAuthorizationAsync(string accessKey,
        CancellationToken cancellationToken)
    {
        ValidateAccessKey(accessKey);
        var request = Envelope(new XElement(Authorization + "autorizacionComprobante",
            new XElement("claveAccesoComprobante", accessKey)));
        var response = await PostAsync(AuthorizationEndpoint, request, accessKey, cancellationToken);
        var root = response.Descendants().FirstOrDefault(element => element.Name.LocalName == "RespuestaAutorizacionComprobante")
            ?? throw new SriProtocolException("La respuesta de autorización no contiene el resultado esperado.");
        var returnedKey = ChildValue(root, "claveAccesoConsultada");
        if (returnedKey.Length > 0 && !string.Equals(returnedKey, accessKey, StringComparison.Ordinal))
        {
            throw new SriProtocolException("La autorización consultada corresponde a otra clave de acceso.");
        }
        var authorization = root.Descendants().FirstOrDefault(element => element.Name.LocalName == "autorizacion");
        if (authorization is null)
        {
            return new SriAuthorizationResult(accessKey, ElectronicDocumentStatus.Pendiente, null, null,
                ParseMessages(root), Guid.NewGuid().ToString("N"));
        }

        var statusText = ChildValue(authorization, "estado");
        var status = statusText switch
        {
            "AUTORIZADO" => ElectronicDocumentStatus.Autorizado,
            "NO AUTORIZADO" => ElectronicDocumentStatus.Rechazado,
            "EN PROCESAMIENTO" => ElectronicDocumentStatus.Pendiente,
            _ => throw new SriProtocolException("El SRI devolvió un estado de autorización desconocido."),
        };
        var authorizationNumber = ChildValue(authorization, "numeroAutorizacion");
        var dateText = ChildValue(authorization, "fechaAutorizacion");
        DateTimeOffset? authorizedAt = DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var parsedDate) ? parsedDate : null;
        if (status == ElectronicDocumentStatus.Autorizado
            && (string.IsNullOrWhiteSpace(authorizationNumber) || authorizedAt is null))
        {
            throw new SriProtocolException("La autorización del SRI no contiene número y fecha verificables.");
        }

        return new SriAuthorizationResult(accessKey, status, authorizationNumber, authorizedAt,
            ParseMessages(authorization), Guid.NewGuid().ToString("N"));
    }

    private async Task<XDocument> PostAsync(Uri endpoint, XDocument envelope, string accessKey,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint)
        {
            Content = new StringContent(envelope.ToString(SaveOptions.DisableFormatting), Encoding.UTF8, "text/xml"),
        };

        HttpResponseMessage response;
        try
        {
            response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new SriOutcomeUnknownException(accessKey);
        }
        catch (HttpRequestException)
        {
            throw new SriOutcomeUnknownException(accessKey);
        }

        using (response)
        {
            if (response.StatusCode is not (HttpStatusCode.OK or HttpStatusCode.Accepted))
            {
                if (endpoint == ReceptionEndpoint)
                {
                    throw new SriOutcomeUnknownException(accessKey);
                }
                throw new SriProtocolException("El servicio de autorización del SRI no respondió correctamente.");
            }

            try
            {
                await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
                using var reader = XmlReader.Create(stream, new XmlReaderSettings
                {
                    DtdProcessing = DtdProcessing.Prohibit,
                    XmlResolver = null,
                    MaxCharactersInDocument = 2_000_000,
                });
                return XDocument.Load(reader);
            }
            catch (XmlException)
            {
                if (endpoint == ReceptionEndpoint)
                {
                    throw new SriOutcomeUnknownException(accessKey);
                }
                throw new SriProtocolException("La respuesta de autorización del SRI no contiene XML válido.");
            }
        }
    }

    private static XDocument Envelope(XElement operation) => new(
        new XElement(Soap + "Envelope", new XAttribute(XNamespace.Xmlns + "soap", Soap),
            new XElement(Soap + "Body", operation)));

    private static SriMessage[] ParseMessages(XElement root) => root.Descendants()
        .Where(element => element.Name.LocalName == "mensaje"
            && element.Elements().Any(child => child.Name.LocalName == "identificador"))
        .Select(element => new SriMessage(ChildValue(element, "identificador"), ChildValue(element, "mensaje"),
            ChildValue(element, "informacionAdicional"), ChildValue(element, "tipo")))
        .ToArray();

    private static string ChildValue(XElement root, string name) =>
        root.Descendants().FirstOrDefault(element => element.Name.LocalName == name)?.Value.Trim() ?? string.Empty;

    private static void ValidateAccessKey(string accessKey)
    {
        if (accessKey is not { Length: 49 } || !accessKey.All(char.IsAsciiDigit))
        {
            throw new ArgumentException("La clave de acceso debe contener 49 dígitos.", nameof(accessKey));
        }
    }

    private static void EnsureSriSignature(string signedXml)
    {
        XDocument document;
        try
        {
            using var stringReader = new StringReader(signedXml);
            using var reader = XmlReader.Create(stringReader, new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
                MaxCharactersInDocument = 1_000_000,
            });
            document = XDocument.Load(reader);
        }
        catch (XmlException)
        {
            throw new ArgumentException("El comprobante firmado no contiene XML válido.", nameof(signedXml));
        }

#pragma warning disable S5332 // XML signature namespace identifiers are identifiers, not clear-text network URLs.
        XNamespace ds = "http://www.w3.org/2000/09/xmldsig#";
        XNamespace xades = "http://uri.etsi.org/01903/v1.3.2#";
#pragma warning restore S5332
        if (document.Descendants(ds + "Signature").Count() != 1
            || !document.Descendants(xades + "SignedProperties").Any()
            || !document.Descendants().Any(element => element.Name.LocalName == "claveAcceso"
                && element.Value.Trim().Length == 49 && element.Value.Trim().All(char.IsAsciiDigit)))
        {
            throw new ArgumentException("El comprobante debe incluir clave de acceso y firma XAdES-BES antes de enviarse.", nameof(signedXml));
        }
    }
}

public sealed class SriOutcomeUnknownException(string accessKey)
    : Exception($"El resultado del envío es incierto. Consulte el SRI por clave de acceso antes de decidir otro envío. Clave: {accessKey}")
{
    public string AccessKey { get; } = accessKey;
}

public sealed class SriProtocolException(string message) : Exception(message);

/// <summary>Safe default until an audited XAdES-BES verifier is selected and configured.</summary>
public sealed class SriSignatureVerificationUnavailable : ISriElectronicSignatureVerifier
{
    public Task<bool> VerifyXadesBesAsync(string signedXml, CancellationToken cancellationToken) =>
        throw new InvalidOperationException("La verificación criptográfica XAdES-BES no está configurada; el envío al SRI está bloqueado.");
}
