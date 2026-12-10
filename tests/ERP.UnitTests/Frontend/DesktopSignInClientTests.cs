using System.Net;
using System.Text;
using System.Web;
using ERP.Frontend.Shared.Session.Oidc;
using Microsoft.Extensions.DependencyInjection;

namespace ERP.UnitTests.Frontend;

/// <summary>Inicio de sesión nativo con PKCE contra un servidor de autorización simulado.</summary>
public sealed class DesktopSignInClientTests
{
    private static readonly Uri Issuer = new("https://api.test/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class AuthServer(Func<HttpRequestMessage, string, HttpResponseMessage?>? overrideStep = null) : HttpMessageHandler
    {
        public string? Challenge { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            if (overrideStep?.Invoke(request, body) is { } custom)
            {
                return custom;
            }

            switch (path)
            {
                case "/account/desktop/login":
                    return new HttpResponseMessage(HttpStatusCode.NoContent);
                case "/connect/authorize":
                    var form = HttpUtility.ParseQueryString(body);
                    Challenge = form["code_challenge"];
                    var redirect = new HttpResponseMessage(HttpStatusCode.Redirect);
                    redirect.Headers.Location = new Uri($"{form["redirect_uri"]}?code=abc123&state={Uri.EscapeDataString(form["state"]!)}");
                    return redirect;
                case "/connect/token":
                    return Json("""{ "access_token": "acceso", "refresh_token": "renovar", "token_type": "Bearer", "expires_in": 3600 }""");
                default:
                    return new HttpResponseMessage(HttpStatusCode.NotFound);
            }
        }
    }

    private static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

    private static OpenIddictTokenClient Client(HttpMessageHandler handler, Uri? issuer = null)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDesktopAuthentication(issuer ?? Issuer, 7890);
        var client = (OpenIddictTokenClient)services.BuildServiceProvider().GetRequiredService<IOidcTokenClient>();
        client.CreateHandler = () => handler;
        return client;
    }

    [Fact]
    public async Task Inicio_correcto_intercambia_el_codigo_por_tokens()
    {
        var server = new AuthServer();

        var tokens = await Client(server).SignInAsync("ana.admin@demo.local", "secreto", Ct);

        Assert.Equal("acceso", tokens.AccessToken);
        Assert.Equal("renovar", tokens.RefreshToken);
        Assert.True(tokens.AccessTokenExpiresAt > DateTimeOffset.UtcNow.AddMinutes(50));
        Assert.False(string.IsNullOrEmpty(server.Challenge));
    }

    [Fact]
    public async Task Exige_https_para_el_servidor_de_inicio_de_sesion()
    {
        var error = await Assert.ThrowsAsync<OidcSignInException>(() =>
            Client(new AuthServer(), new Uri("http://api.test/")).SignInAsync("a@b.c", "x", Ct));

        Assert.Contains("HTTPS", error.Message, StringComparison.Ordinal);
    }

    public static TheoryData<string, string> Failures => new()
    {
        { "credenciales", "Correo o contraseña incorrectos" },
        { "login-inesperado", "problema de configuración" },
        { "sin-redireccion", "No se pudo completar la autorización" },
        { "otra-direccion", "No se pudo completar la autorización" },
        { "estado-distinto", "El servidor rechazó el inicio de sesión" },
        { "error-autorizacion", "El servidor rechazó el inicio de sesión" },
        { "token-rechazado", "El servidor rechazó la autorización" },
        { "token-invalido", "El servidor no entregó una sesión válida" },
        { "token-sin-acceso", "El servidor no entregó un token de acceso" },
        { "json-roto", "problema de configuración" },
        { "servidor-caido", "No se pudo contactar al servidor" },
        { "tiempo-agotado", "tardó demasiado" },
    };

    [Theory]
    [MemberData(nameof(Failures))]
    public async Task Cada_falla_del_flujo_se_traduce_en_un_mensaje_claro(string scenario, string expected)
    {
        var server = new AuthServer((request, body) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            var form = HttpUtility.ParseQueryString(body);
            HttpResponseMessage Redirect(string location)
            {
                var response = new HttpResponseMessage(HttpStatusCode.Redirect);
                response.Headers.Location = new Uri(location);
                return response;
            }

            return (scenario, path) switch
            {
                ("credenciales", "/account/desktop/login") => new HttpResponseMessage(HttpStatusCode.Unauthorized),
                ("login-inesperado", "/account/desktop/login") => new HttpResponseMessage(HttpStatusCode.OK),
                ("sin-redireccion", "/connect/authorize") => new HttpResponseMessage(HttpStatusCode.OK),
                ("otra-direccion", "/connect/authorize") => Redirect("https://otro.test/callback?code=x"),
                ("estado-distinto", "/connect/authorize") => Redirect($"{form["redirect_uri"]}?code=x&state=otro"),
                ("error-autorizacion", "/connect/authorize") => Redirect($"{form["redirect_uri"]}?error=access_denied&state={Uri.EscapeDataString(form["state"]!)}"),
                ("token-rechazado", "/connect/token") => Json("""{ "error": "invalid_grant" }""", HttpStatusCode.BadRequest),
                ("token-invalido", "/connect/token") => Json("""{ "access_token": "a", "refresh_token": null, "token_type": "Bearer", "expires_in": 60 }"""),
                ("token-sin-acceso", "/connect/token") => Json("""{ "access_token": "", "refresh_token": "r", "token_type": "bearer", "expires_in": 60 }"""),
                ("json-roto", "/connect/token") => Json("{ roto"),
                ("servidor-caido", "/account/desktop/login") => throw new HttpRequestException("sin red"),
                ("tiempo-agotado", "/account/desktop/login") => throw new TaskCanceledException("tiempo"),
                _ => null,
            };
        });

        var error = await Assert.ThrowsAsync<OidcSignInException>(() => Client(server).SignInAsync("ana.admin@demo.local", "secreto", Ct));

        Assert.Contains(expected, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Renovar_o_revocar_sin_servidor_disponible_informa_el_problema()
    {
        var client = Client(new AuthServer());

        await Assert.ThrowsAsync<OidcSignInException>(() => client.RefreshAsync("renovar", Ct));
        await Assert.ThrowsAsync<OidcSignInException>(() => client.RevokeAsync("renovar", Ct));
    }
}
