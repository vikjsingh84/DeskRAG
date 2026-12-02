using DeskRAG.Api.Endpoints;
using DeskRAG.Api.Options;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace DeskRAG.Api.Auth;

public static class AuthRegistration
{
    public static IServiceCollection AddDeskRagAuth(this IServiceCollection services)
    {
        services.TryAddSingletonTimeProvider();
        services.AddSingleton<SigningKeyProvider>();
        services.AddSingleton<TokenService>();

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<AuthOptions>, SigningKeyProvider, IHostEnvironment>((jwt, auth, keys, env) =>
            {
                var o = auth.Value;
                jwt.MapInboundClaims = false;
                jwt.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidAudience = o.Audience,
                    NameClaimType = "name",
                    RoleClaimType = o.RoleClaim,
                    ClockSkew = TimeSpan.FromMinutes(1),
                };

                if (!string.IsNullOrWhiteSpace(o.Authority))
                {
                    // External OpenID Connect provider: keys and issuer come from its discovery document.
                    jwt.Authority = o.Authority;
                    jwt.RequireHttpsMetadata = !env.IsDevelopment();
                }
                else
                {
                    jwt.TokenValidationParameters.ValidIssuer = o.Issuer;
                    jwt.TokenValidationParameters.IssuerSigningKey = keys.Key;
                }
            });
        services.AddAuthorization();
        return services;
    }

    private static void TryAddSingletonTimeProvider(this IServiceCollection services)
    {
        if (services.All(d => d.ServiceType != typeof(TimeProvider))) services.AddSingleton(TimeProvider.System);
    }

    /// <summary>
    /// Resolves the <see cref="Caller"/> for every request. A request that presents a bearer token which fails
    /// validation (expired, tampered, wrong issuer) gets a 401 instead of silently falling back to the public tier,
    /// so the browser can sign the user out and say why.
    /// </summary>
    public static IApplicationBuilder UseCallerResolution(this IApplicationBuilder app) => app.Use(async (context, next) =>
    {
        var roleClaim = context.RequestServices.GetRequiredService<IOptions<AuthOptions>>().Value.RoleClaim;
        var caller = Caller.From(context.User, roleClaim);
        if (!caller.IsAuthenticated && context.Request.Headers.Authorization.Count > 0)
        {
            await Problems.Write(context, StatusCodes.Status401Unauthorized, "session_expired",
                "Your session has ended",
                "Sign in again to continue. You can keep chatting as a customer in the meantime.");
            return;
        }
        context.Items[typeof(Caller)] = caller;
        await next();
    });
}
