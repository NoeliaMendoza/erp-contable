using System.Security.Claims;
using ERP.BuildingBlocks.Tenancy;
using ERP.Modules.Accounting.Services;
using ERP.Modules.Platform.Models;
using ERP.Modules.Platform.Services;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;
using OidcErrors = OpenIddict.Abstractions.OpenIddictConstants.Errors;

namespace ERP.Api.Security.Oidc;

/// <summary>
/// Endpoints del emisor OIDC y la página de inicio de sesión. Son anónimos por naturaleza (los usa el navegador antes de
/// existir un token), por eso viven en el host y no en <c>Controllers/</c> de un módulo.
/// <list type="bullet">
/// <item><c>/connect/authorize</c>: exige la cookie de inicio de sesión; si falta, redirige a <c>/account/login</c>.</item>
/// <item><c>/connect/token</c>: canjea el código (con PKCE) o el token de renovación, comprobando que la persona siga activa.</item>
/// <item><c>/account/login</c>: formulario de correo y contraseña (Identity), con antifalsificación y bloqueo por intentos.</item>
/// <item><c>/account/desktop/login</c>: valida las credenciales del formulario nativo y prepara la autorización.</item>
/// </list>
/// </summary>
internal static class OidcEndpoints
{
    public const string AuthorizePath = "/connect/authorize";
    public const string TokenPath = "/connect/token";
    public const string LoginPath = "/account/login";
    public const string DesktopLoginPath = "/account/desktop/login";
    public const string RegisterPath = "/account/register";

    /// <summary>Marca que agrega la página de inicio de sesión cuando el usuario pulsa Cancelar.</summary>
    internal const string CancelParameter = "erp_cancel";

    public static IEndpointRouteBuilder MapErpOidcEndpoints(this IEndpointRouteBuilder endpoints)
    {
        endpoints.MapMethods(AuthorizePath, [HttpMethods.Get, HttpMethods.Post], AuthorizeAsync).ExcludeFromDescription();
        endpoints.MapPost(TokenPath, ExchangeAsync).ExcludeFromDescription();
        endpoints.MapGet(LoginPath, ShowLogin).ExcludeFromDescription();
        endpoints.MapPost(LoginPath, SubmitLoginAsync).ExcludeFromDescription();
        endpoints.MapPost(DesktopLoginPath, SubmitDesktopLoginAsync).AllowAnonymous().ExcludeFromDescription();
        endpoints.MapPost(RegisterPath, RegisterAsync).AllowAnonymous()
            .RequireRateLimiting(RegistrationRateLimit.PolicyName).ExcludeFromDescription();
        return endpoints;
    }

    private static async Task<IResult> AuthorizeAsync(HttpContext context, IUserDirectory directory)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("No se pudo leer la solicitud OpenID Connect.");

        if (request.GetParameter(CancelParameter) is not null)
        {
            await context.SignOutAsync(IdentityConstants.ApplicationScheme);
            return Deny(OidcErrors.AccessDenied, "El usuario canceló el inicio de sesión.");
        }

        var login = await context.AuthenticateAsync(IdentityConstants.ApplicationScheme);
        if (!login.Succeeded || !Guid.TryParse(login.Principal.FindFirstValue(Claims.Subject), out var userId))
        {
            if (request.HasPromptValue(PromptValues.None))
            {
                return Deny(OidcErrors.LoginRequired, "Se requiere iniciar sesión.");
            }

            var returnUrl = context.Request.PathBase + context.Request.Path + QueryString.Create(
                request.GetParameters().Select(p => KeyValuePair.Create(p.Key, (StringValues)p.Value.ToString())));
            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = returnUrl },
                [IdentityConstants.ApplicationScheme]);
        }

        // La cookie de inicio de sesión dura solo este intercambio: cada inicio desde el escritorio pide credenciales,
        // así "Cerrar sesión" en la aplicación no deja una sesión reutilizable en el navegador.
        await context.SignOutAsync(IdentityConstants.ApplicationScheme);

        var user = await directory.FindActiveUserAsync(userId, context.RequestAborted);
        if (user is null)
        {
            return Deny(OidcErrors.AccessDenied, "La cuenta no está activa.");
        }

        var principal = CreatePrincipal(user, request.GetScopes());
        return Results.SignIn(principal, authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static async Task<IResult> ExchangeAsync(HttpContext context, IUserDirectory directory, UserManager<ErpIdentityUser> users)
    {
        var request = context.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("No se pudo leer la solicitud OpenID Connect.");

        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
        {
            return Deny(OidcErrors.UnsupportedGrantType, "Tipo de concesión no admitido.");
        }

        // OpenIddict ya validó el código/token, el PKCE (code_verifier), el cliente y la redirección.
        var result = await context.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        if (!Guid.TryParse(result.Principal?.GetClaim(Claims.Subject), out var userId))
        {
            return Deny(OidcErrors.InvalidGrant, "El token ya no es válido.");
        }

        var user = await directory.FindActiveUserAsync(userId, context.RequestAborted);
        var credentials = await users.FindByIdAsync(userId.ToString());
        if (user is null || credentials is null || await users.IsLockedOutAsync(credentials))
        {
            return Deny(OidcErrors.InvalidGrant, "La cuenta ya no puede iniciar sesión.");
        }

        return Results.SignIn(CreatePrincipal(user, result.Principal!.GetScopes()),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    private static IResult ShowLogin(HttpContext context, IAntiforgery antiforgery, string? returnUrl) =>
        IsValidReturnUrl(returnUrl)
            ? LoginPage.Render(context, antiforgery, returnUrl!, error: null)
            : LoginPage.RenderInvalidRequest(context);

    private static async Task<IResult> SubmitLoginAsync(
        HttpContext context,
        IAntiforgery antiforgery,
        UserManager<ErpIdentityUser> users,
        SignInManager<ErpIdentityUser> signIn,
        IUserDirectory directory,
        ILoggerFactory loggers)
    {
        var form = await context.Request.ReadFormAsync(context.RequestAborted);
        var returnUrl = form["returnUrl"].ToString();
        if (!IsValidReturnUrl(returnUrl))
        {
            return LoginPage.RenderInvalidRequest(context);
        }

        if (!await antiforgery.IsRequestValidAsync(context))
        {
            return LoginPage.Render(context, antiforgery, returnUrl, "La página expiró. Vuelva a intentarlo.");
        }

        if (form["action"] == "cancel")
        {
            return Results.Redirect($"{returnUrl}&{CancelParameter}=true");
        }

        const string rejected = "Correo o contraseña incorrectos.";
        var email = form["email"].ToString().Trim();
        var password = form["password"].ToString();
        if (email.Length == 0 || password.Length == 0)
        {
            return LoginPage.Render(context, antiforgery, returnUrl, "Ingrese su correo y su contraseña.", email);
        }

        var (userId, check) = await VerifyCredentialsAsync(context, users, signIn, directory, email, password);
        if (check.IsLockedOut)
        {
            loggers.CreateLogger(typeof(OidcEndpoints)).LogWarning("Cuenta {UserId} bloqueada por intentos fallidos.", userId);
            return LoginPage.Render(context, antiforgery, returnUrl,
                "La cuenta está bloqueada temporalmente por varios intentos fallidos. Intente de nuevo en unos minutos.", email);
        }

        if (!check.Succeeded)
        {
            return LoginPage.Render(context, antiforgery, returnUrl, rejected, email);
        }

        await StartAuthorizationSessionAsync(context, userId);
        return Results.Redirect(returnUrl);
    }

    private static async Task<IResult> SubmitDesktopLoginAsync(
        HttpContext context,
        DesktopCredentials input,
        UserManager<ErpIdentityUser> users,
        SignInManager<ErpIdentityUser> signIn,
        IUserDirectory directory)
    {
        context.Response.Headers.CacheControl = "no-store";

        // El formulario nativo usa HTTPS y JSON. La sesión de autorización solo dura hasta emitir el código.
        if (!context.Request.IsHttps)
        {
            return Results.BadRequest();
        }

        var email = input.Email?.Trim();
        if (email is not { Length: > 0 and <= 256 } || input.Password is not { Length: > 0 and <= 1024 })
        {
            return Results.BadRequest();
        }

        var (userId, check) = await VerifyCredentialsAsync(context, users, signIn, directory, email, input.Password,
            rejectTwoFactor: true);
        if (!check.Succeeded)
        {
            return Results.Unauthorized();
        }

        await StartAuthorizationSessionAsync(context, userId, TimeSpan.FromMinutes(2));
        return Results.NoContent();
    }

    /// <summary>
    /// Alta pública de un emprendedor: crea su cuenta y su empresa y lo deja como administrador. Luego inicia sesión
    /// con el formulario normal. Solo por HTTPS y con límite de intentos por dirección IP.
    /// </summary>
    private static async Task<IResult> RegisterAsync(
        HttpContext context,
        AccountRegistration input,
        AccountRegistrationService registration,
        IServiceProvider services,
        TimeProvider clock,
        ILoggerFactory loggers)
    {
        context.Response.Headers.CacheControl = "no-store";
        if (!context.Request.IsHttps)
        {
            return Results.BadRequest();
        }

        var result = await registration.RegisterAsync(input, context.RequestAborted);

        // Los doce meses contables del año quedan abiertos para que pueda vender y comprar desde el primer día.
        try
        {
            await services.GetRequiredService<AccountingPeriodService>()
                .GenerateYearAsync(clock.GetUtcNow().Year, context.RequestAborted);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            loggers.CreateLogger(typeof(OidcEndpoints)).LogWarning(ex,
                "La empresa {TenantId} se creó sin períodos contables; se generan desde Contabilidad.", result.TenantId);
        }

        return Results.Created($"/api/v1/tenant/current", new { result.UserId, result.TenantId, result.Email, result.CompanyName });
    }

    private static async Task<(Guid UserId, SignInResult Result)> VerifyCredentialsAsync(
        HttpContext context, UserManager<ErpIdentityUser> users, SignInManager<ErpIdentityUser> signIn,
        IUserDirectory directory, string email, string password, bool rejectTwoFactor = false)
    {
        var credentials = await users.FindByEmailAsync(email);
        if (credentials is null || await directory.FindActiveUserAsync(credentials.Id, context.RequestAborted) is null)
        {
            return (Guid.Empty, SignInResult.Failed);
        }

        var check = await signIn.CheckPasswordSignInAsync(credentials, password, lockoutOnFailure: true);
        if (check.Succeeded && rejectTwoFactor && await users.GetTwoFactorEnabledAsync(credentials))
        {
            return (Guid.Empty, SignInResult.TwoFactorRequired);
        }

        return (credentials.Id, check);
    }

    private static Task StartAuthorizationSessionAsync(HttpContext context, Guid userId, TimeSpan? lifetime = null)
    {
        var identity = new ClaimsIdentity([new Claim(Claims.Subject, userId.ToString())], IdentityConstants.ApplicationScheme);
        var properties = lifetime is { } duration ? new AuthenticationProperties { ExpiresUtc = DateTimeOffset.UtcNow + duration } : null;
        return context.SignInAsync(IdentityConstants.ApplicationScheme, new ClaimsPrincipal(identity), properties);
    }

    private sealed class DesktopCredentials
    {
        public string? Email { get; init; }
        public string? Password { get; init; }
    }

    /// <summary>Solo se vuelve a la autorización OIDC de este mismo servidor (evita redirecciones abiertas).</summary>
    internal static bool IsValidReturnUrl(string? returnUrl) =>
        !string.IsNullOrEmpty(returnUrl)
        && returnUrl.StartsWith(AuthorizePath + "?", StringComparison.Ordinal)
        && !returnUrl.Contains('\\', StringComparison.Ordinal)
        && Uri.TryCreate(returnUrl, UriKind.Relative, out _);

    private static ClaimsPrincipal CreatePrincipal(DirectoryUser user, IEnumerable<string> scopes)
    {
        var identity = new ClaimsIdentity(
            authenticationType: TokenValidationParameters.DefaultAuthenticationType,
            nameType: Claims.Name,
            roleType: Claims.Role);

        identity.SetClaim(Claims.Subject, user.Id.ToString())
            .SetClaim(Claims.Email, user.Email)
            .SetClaim(Claims.Name, user.DisplayName);

        // Sin roles en el token: los permisos son por empresa y la API los consulta en cada solicitud.
        identity.SetScopes(scopes);
        identity.SetResources(OidcSettings.ApiResource);
        identity.SetDestinations(static claim => claim.Type switch
        {
            Claims.Name or Claims.Email when claim.Subject?.HasScope(claim.Type == Claims.Name ? Scopes.Profile : Scopes.Email) == true =>
                [Destinations.AccessToken, Destinations.IdentityToken],
            _ => [Destinations.AccessToken],
        });

        return new ClaimsPrincipal(identity);
    }

    private static IResult Deny(string error, string description) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }),
        [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}
