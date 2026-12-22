using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace ERP.Api.Security.Oidc;

/// <summary>
/// Límite de altas de cuenta por dirección IP: evita que la ruta pública de registro se use para crear cuentas en masa.
/// Por defecto 5 registros cada 10 minutos; se ajusta con <c>Registration:PermitLimit</c>.
/// </summary>
internal static class RegistrationRateLimit
{
    public const string PolicyName = "registro";

    public static IServiceCollection AddRegistrationRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        var limit = int.TryParse(configuration["Registration:PermitLimit"], out var value) && value > 0 ? value : 5;
        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(PolicyName, context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "desconocida",
                _ => new FixedWindowRateLimiterOptions { PermitLimit = limit, Window = TimeSpan.FromMinutes(10), QueueLimit = 0 }));
        });
    }
}
