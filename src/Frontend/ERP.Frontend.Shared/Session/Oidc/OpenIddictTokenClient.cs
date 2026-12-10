using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Web;
using Microsoft.Extensions.DependencyInjection;
using OpenIddict.Abstractions;
using OpenIddict.Client;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace ERP.Frontend.Shared.Session.Oidc;

/// <summary>Inicio nativo con PKCE; OpenIddict gestiona la renovación y revocación.</summary>
internal sealed class OpenIddictTokenClient(OpenIddictClientService service, DesktopAuthorizationEndpoint endpoint, TimeProvider clock) : IOidcTokenClient
{
    private const string ServerUnavailable =
        "No se pudo contactar al servidor de inicio de sesión. Verifique que la API esté en ejecución y la dirección configurada.";

    private const string ClientMisconfigured =
        "No se pudo iniciar sesión por un problema de configuración de la aplicación. Contacte al administrador.";

    /// <summary>Crea el manejador HTTP de cada intento; las pruebas lo reemplazan por un servidor simulado.</summary>
    internal Func<HttpMessageHandler> CreateHandler { get; set; } = () => new HttpClientHandler { AllowAutoRedirect = false };

    public async Task<OidcTokens> SignInAsync(string email, string password, CancellationToken cancellationToken)
    {
        if (endpoint.Issuer.Scheme != Uri.UriSchemeHttps)
        {
            throw new OidcSignInException("El servidor de inicio de sesión debe usar HTTPS.");
        }

        // Cada intento tiene su propia cookie, solamente durante la autorización.
        using var handler = CreateHandler();
        using var http = new HttpClient(handler) { BaseAddress = endpoint.Issuer, Timeout = TimeSpan.FromSeconds(20) };
        try
        {
            using var login = await http.PostAsJsonAsync("account/desktop/login",
                new { Email = email, Password = password }, cancellationToken);
            if (login.StatusCode == HttpStatusCode.Unauthorized)
            {
                throw new OidcSignInException("Correo o contraseña incorrectos, o la cuenta está bloqueada o inactiva.");
            }

            if (login.StatusCode != HttpStatusCode.NoContent)
            {
                throw new OidcSignInException(ClientMisconfigured);
            }

            var verifier = Base64Url(RandomNumberGenerator.GetBytes(32));
            var challenge = Base64Url(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
            var state = Base64Url(RandomNumberGenerator.GetBytes(32));
            var redirectUri = endpoint.Callback.AbsoluteUri;
            using var authorize = await PostFormAsync(http, "connect/authorize", new()
            {
                ["client_id"] = DesktopAuthenticationRegistration.ClientId,
                ["response_type"] = ResponseTypes.Code,
                ["redirect_uri"] = redirectUri,
                ["scope"] = Scopes.OfflineAccess,
                ["prompt"] = PromptValues.None,
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = CodeChallengeMethods.Sha256,
                ["state"] = state,
            }, cancellationToken);
            var code = ReadAuthorizationCode(authorize, endpoint.Callback, state);

            using var exchange = await PostFormAsync(http, "connect/token", new()
            {
                ["client_id"] = DesktopAuthenticationRegistration.ClientId,
                ["grant_type"] = GrantTypes.AuthorizationCode,
                ["redirect_uri"] = redirectUri,
                ["code"] = code,
                ["code_verifier"] = verifier,
            }, cancellationToken);
            if (!exchange.IsSuccessStatusCode)
            {
                throw new OidcSignInException("El servidor rechazó la autorización. Vuelva a iniciar sesión.");
            }

            var token = await exchange.Content.ReadFromJsonAsync<DesktopTokenResponse>(cancellationToken);
            if (token is null || token.ExpiresIn <= 0 || string.IsNullOrEmpty(token.RefreshToken)
                || !string.Equals(token.TokenType, "Bearer", StringComparison.OrdinalIgnoreCase))
            {
                throw new OidcSignInException("El servidor no entregó una sesión válida.");
            }

            return ToTokens(token.AccessToken, clock.GetUtcNow().AddSeconds(token.ExpiresIn), token.RefreshToken);
        }
        catch (OperationCanceledException ex) when (!cancellationToken.IsCancellationRequested)
        {
            throw new OidcSignInException("El servidor tardó demasiado en responder. Vuelva a intentarlo.", inner: ex);
        }
        catch (HttpRequestException ex)
        {
            throw new OidcSignInException(ServerUnavailable, inner: ex);
        }
        catch (JsonException ex)
        {
            throw new OidcSignInException(ClientMisconfigured, inner: ex);
        }
    }

    private static async Task<HttpResponseMessage> PostFormAsync(
        HttpClient http, string path, Dictionary<string, string> values, CancellationToken cancellationToken)
    {
        using var form = new FormUrlEncodedContent(values);
        return await http.PostAsync(path, form, cancellationToken);
    }

    private static string ReadAuthorizationCode(HttpResponseMessage response, Uri callback, string state)
    {
        var location = response.Headers.Location;
        if (response.StatusCode != HttpStatusCode.Redirect || location is not { IsAbsoluteUri: true }
            || location.GetLeftPart(UriPartial.Path) != callback.AbsoluteUri || location.Fragment.Length > 0)
        {
            throw new OidcSignInException("No se pudo completar la autorización de Orvix.");
        }

        // Se valida la respuesta de bucle local sin navegar a ella ni abrir un puerto en el equipo.
        var parameters = HttpUtility.ParseQueryString(location.Query);
        var code = parameters["code"];
        if (parameters["state"] != state || parameters["error"] is not null || string.IsNullOrEmpty(code))
        {
            throw new OidcSignInException("El servidor rechazó el inicio de sesión. Vuelva a intentarlo.");
        }

        return code;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private sealed record DesktopTokenResponse(
        [property: JsonPropertyName("access_token")] string? AccessToken,
        [property: JsonPropertyName("refresh_token")] string? RefreshToken,
        [property: JsonPropertyName("token_type")] string? TokenType,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);

    public async Task<OidcTokens> RefreshAsync(string refreshToken, CancellationToken cancellationToken)
    {
        try
        {
            var result = await service.AuthenticateWithRefreshTokenAsync(new()
            {
                CancellationToken = cancellationToken,
                RefreshToken = refreshToken,
            });

            return ToTokens(result.AccessToken, result.AccessTokenExpirationDate, result.RefreshToken ?? refreshToken);
        }
        catch (OpenIddictExceptions.ProtocolException ex)
        {
            throw new OidcSignInException("La sesión expiró.", inner: ex);
        }
        catch (InvalidOperationException ex)
        {
            throw new OidcSignInException(ServerUnavailable, inner: ex);
        }
    }

    public async Task RevokeAsync(string refreshToken, CancellationToken cancellationToken)
    {
        try
        {
            await service.RevokeTokenAsync(new()
            {
                CancellationToken = cancellationToken,
                Token = refreshToken,
                TokenTypeHint = TokenTypeHints.RefreshToken,
            });
        }
        catch (Exception ex) when (ex is OpenIddictExceptions.ProtocolException or InvalidOperationException)
        {
            throw new OidcSignInException("No se pudo revocar el token.", inner: ex);
        }
    }

    private static OidcTokens ToTokens(string? accessToken, DateTimeOffset? expiresAt, string? refreshToken) =>
        string.IsNullOrEmpty(accessToken)
            ? throw new OidcSignInException("El servidor no entregó un token de acceso.")
            : new OidcTokens(accessToken, expiresAt ?? DateTimeOffset.UtcNow.AddMinutes(5), refreshToken);
}

internal sealed record DesktopAuthorizationEndpoint(Uri Issuer, Uri Callback);

/// <summary>Registro de la sesión OIDC del escritorio en el contenedor de dependencias.</summary>
public static class DesktopAuthenticationRegistration
{
    public const string ClientId = "erp-desktop";

    /// <summary>Configura el cliente público y su URI de retorno registrada en la API.</summary>
    public static IServiceCollection AddDesktopAuthentication(this IServiceCollection services, Uri issuer, int redirectPort)
    {
        services.AddOpenIddict().AddClient(options =>
        {
            options.AllowRefreshTokenFlow();

            options.DisableTokenStorage();
            options.UseSystemNetHttp().SetProductInformation(typeof(DesktopAuthenticationRegistration).Assembly);

            options.AddRegistration(new OpenIddictClientRegistration
            {
                Issuer = issuer,
                ClientId = ClientId,
            });
        });

        services.AddSingleton(new DesktopAuthorizationEndpoint(issuer,
            new UriBuilder(Uri.UriSchemeHttp, "localhost", redirectPort, "callback/login/local").Uri));
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<IOidcTokenClient, OpenIddictTokenClient>();
        services.AddSingleton<OidcAuthenticationService>();
        services.AddSingleton<IAuthenticationService>(sp => sp.GetRequiredService<OidcAuthenticationService>());
        services.AddSingleton<IAccessTokenProvider>(sp => sp.GetRequiredService<OidcAuthenticationService>());
        return services;
    }
}
