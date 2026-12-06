using System.Text;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using RollForBrew.Api.Problems;

namespace RollForBrew.Api.Auth;

public sealed record Caller(string Subject, string ClaimsJson)
{
    private string? _playerId;

    /// <summary>The real caller's player id: <c>user_metadata.sub</c> (the Google sub) when the token
    /// carries one, otherwise the auth user id. It is the rule <c>upsert_player_from_auth_user</c>
    /// keys <c>players.id</c> on, read from the validated JWT instead of <c>auth.users</c>, which the
    /// API's role cannot read (ADR 0013). The token's user_metadata is copied from
    /// <c>raw_user_meta_data</c> when it is issued, and the Google sub never changes.</summary>
    public string PlayerId => _playerId ??= ReadPlayerId(Subject, ClaimsJson);

    private static string ReadPlayerId(string subject, string claimsJson)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(claimsJson);
        return doc.RootElement.TryGetProperty("user_metadata", out var meta)
            && meta.ValueKind == System.Text.Json.JsonValueKind.Object
            && meta.TryGetProperty("sub", out var sub)
            && sub.ValueKind == System.Text.Json.JsonValueKind.String
                ? sub.GetString()!
                : subject;
    }
}

public static class AuthSetup
{
    private const string CallerKey = "rfb.caller";

    public static IServiceCollection AddSupabaseJwt(this IServiceCollection services, IConfiguration cfg)
    {
        services.AddSingleton<IJwksSource>(_ =>
        {
            var url = cfg["JWKS_URL"];
            return string.IsNullOrWhiteSpace(url) ? new UnconfiguredJwksSource() : new HttpJwksSource(url);
        });

        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();
        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IJwksSource>((o, jwks) =>
            {
                var issuer = cfg["JWT_ISSUER"];
                if (string.IsNullOrWhiteSpace(issuer))
                    issuer = $"https://{cfg["SUPABASE_PROJECT_REF"]}.supabase.co/auth/v1";
                o.MapInboundClaims = false;
                o.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidIssuer = issuer,
                    ValidateAudience = true,
                    ValidAudience = cfg["JWT_AUDIENCE"] ?? "authenticated",
                    ValidateLifetime = true,
                    ClockSkew = TimeSpan.FromSeconds(30),
                    RequireSignedTokens = true,
                    ValidateIssuerSigningKey = true,
                    ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256, SecurityAlgorithms.RsaSha256],
                    IssuerSigningKeyResolver = (_, _, kid, _) =>
                    {
                        var keys = jwks.GetKeys().GetSigningKeys().Where(k => k.KeyId == kid).ToList();
                        if (keys.Count == 0)
                        {
                            jwks.RequestRefresh();
                            keys = jwks.GetKeys().GetSigningKeys().Where(k => k.KeyId == kid).ToList();
                        }
                        return keys;
                    },
                };
                o.Events = new JwtBearerEvents
                {
                    OnTokenValidated = ctx =>
                    {
                        var jwt = (JsonWebToken)ctx.SecurityToken;
                        var sub = jwt.Subject;
                        if (string.IsNullOrEmpty(sub)) { ctx.Fail("no sub"); return Task.CompletedTask; }
                        var payload = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(jwt.EncodedPayload));
                        ctx.HttpContext.Items[CallerKey] = new Caller(sub, payload);
                        return Task.CompletedTask;
                    },
                    OnChallenge = async ctx =>
                    {
                        ctx.HandleResponse();
                        await ProblemResponses.WriteAsync(ctx.HttpContext, 401, "unauthenticated", "Sign in again.");
                    },
                };
            });
        services.AddAuthorizationBuilder().SetFallbackPolicy(
            new Microsoft.AspNetCore.Authorization.AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());
        return services;
    }

    public static Caller GetCaller(this HttpContext ctx) =>
        ctx.Items[CallerKey] as Caller ?? throw new InvalidOperationException("No validated caller on this request.");
}
