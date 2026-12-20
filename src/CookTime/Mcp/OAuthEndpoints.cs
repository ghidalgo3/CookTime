using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.Extensions.Options;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace CookTime.Mcp;

public static class OAuthEndpoints
{

    public static void MapOAuthEndpoints(this WebApplication app)
    {
        app.MapGet("/.well-known/oauth-protected-resource/mcp", ResourceMetadata);
        app.MapGet("/.well-known/oauth-protected-resource", ResourceMetadata);
        app.MapMethods("/oauth/authorize", ["GET", "POST"], Authorize);
        app.MapPost("/oauth/token", Exchange);
    }

    private static IResult ResourceMetadata(IOptions<McpOptions> options) =>
        Results.Json(
            new
            {
                resource = new Uri(new Uri(options.Value.Issuer!), "/mcp").AbsoluteUri,
                authorization_servers = new[] { options.Value.Issuer!.TrimEnd('/') + "/" },
                scopes_supported = new[]
                {
                    McpServiceExtensions.ReadScope,
                    McpServiceExtensions.WriteScope,
                    McpServiceExtensions.IngredientScope,
                },
                bearer_methods_supported = new[] { "header" },
            }
        );

    private static async Task<IResult> Authorize(
        HttpContext context,
        IAntiforgery antiforgery,
        IOptions<McpOptions> options
    )
    {
        var request = context.GetOpenIddictServerRequest()!;
        var resource = new Uri(new Uri(options.Value.Issuer!), "/mcp").AbsoluteUri;
        var client = options.Value.FindClient(request.ClientId);
        if (client is null || !request.GetResources().SequenceEqual([resource]))
            return Deny(Errors.InvalidTarget, "Use the configured client and CookTime MCP resource.");
        if (!request.HasScope(McpServiceExtensions.ReadScope) && !request.HasScope(McpServiceExtensions.WriteScope))
            return Deny(Errors.InvalidScope, "Request recipe read or write access.");
        var clientName = client.DisplayName;
        if (request.GetPromptValues().Contains(PromptValues.None))
        {
            return Deny(
                Errors.ConsentRequired,
                "Explicit consent is required to connect this client."
            );
        }

        var authentication = await context.AuthenticateAsync(
            CookieAuthenticationDefaults.AuthenticationScheme
        );
        var principal = authentication.Principal;
        context.Response.Headers.CacheControl = "no-store";
        context.Response.Headers["Referrer-Policy"] = "no-referrer";
        context.Response.Headers.ContentSecurityPolicy =
            "default-src 'none'; style-src 'unsafe-inline'; frame-ancestors 'none'; base-uri 'none'";
        string Encode(string value) => HtmlEncoder.Default.Encode(value);
        var displayClient = Encode(clientName);
        var callback = new Uri(request.RedirectUri!);
        if (!Guid.TryParse(principal?.FindFirst("db_user_id")?.Value, out var userId))
        {
            if (!HttpMethods.IsGet(context.Request.Method))
                return Deny(Errors.LoginRequired, "Start the connection again.");
            var resume = Uri.EscapeDataString(context.Request.QueryString.Value!);
            return Results.Challenge(new AuthenticationProperties
            {
                RedirectUri = "/api/auth/google-success?mcpResume=" + resume
            }, ["Google"]);
        }

        if (HttpMethods.IsGet(context.Request.Method))
        {
            var token = antiforgery.GetAndStoreTokens(context);
            string permissions = request.HasScope(McpServiceExtensions.WriteScope)
                ? "Read, create, replace and delete recipes you have permission to manage."
                : "Read and search recipes.";
            if (request.HasScope(McpServiceExtensions.IngredientScope))
                permissions += request.HasScope(McpServiceExtensions.WriteScope)
                    ? " Administrators can also read, replace and delete shared ingredient relationships and nutrition links."
                    : " Administrators can also read shared ingredient relationships and nutrition links.";
            var account = Encode(principal!.Identity?.Name ?? userId.ToString());
            string fields = string.Concat(
                request
                    .GetParameters()
                    .Where(p => p.Key != "decision" && p.Key != token.FormFieldName)
                    .Select(parameter =>
                        $"<input type=\"hidden\" name=\"{Encode(parameter.Key)}\" value=\"{Encode(parameter.Value.ToString() ?? "")}\">"
                    )
            );
            return Html(
                $"<h1>Allow {displayClient} to access CookTime?</h1><p>Signed in as {account}.</p><p>{permissions}</p><p>Return to {Encode(callback.Host)} after consent.</p>" +
                $"<form method='post' action='/oauth/authorize'>{fields}<input type='hidden' name='{Encode(token.FormFieldName)}' value='{Encode(token.RequestToken!)}'><button name='decision' value='allow'>Allow access</button><button name='decision' value='deny'>Cancel</button></form>"
            );
        }
        try
        {
            await antiforgery.ValidateRequestAsync(context);
        }
        catch (AntiforgeryValidationException)
        {
            return Html(
                "<h1>Consent session expired</h1><p>No new access was granted. Return to your client and start connecting CookTime again.</p>",
                StatusCodes.Status400BadRequest
            );
        }
        var form = await context.Request.ReadFormAsync();
        if (form["decision"] != "allow")
        {
            return Deny(Errors.AccessDenied, "The user denied access.");
        }

        var identity = new ClaimsIdentity("OAuth", Claims.Name, Claims.Role);
        identity.SetClaim(Claims.Subject, userId.ToString("D"));
        identity.SetScopes(request.GetScopes());
        identity.SetResources(resource);
        identity.SetDestinations(_ => [Destinations.AccessToken]);
        return Results.SignIn(
            new ClaimsPrincipal(identity),
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme
        );
    }

    private static async Task<IResult> Exchange(
        HttpContext context,
        CookTime.Services.RecipeService recipes,
        IOptions<McpOptions> options
    )
    {
        var request = context.GetOpenIddictServerRequest()!;
        var authentication = await context.AuthenticateAsync(
            OpenIddictServerAspNetCoreDefaults.AuthenticationScheme
        );
        var principal = authentication.Principal;
        var resource = new Uri(new Uri(options.Value.Issuer!), "/mcp").AbsoluteUri;
        if (principal is null || options.Value.FindClient(request.ClientId) is null ||
            !Guid.TryParse(principal.GetClaim(Claims.Subject), out var id) ||
            await recipes.GetActorAsync(id) is null)
        {
            return Deny(Errors.InvalidGrant, "This account is no longer available.");
        }

        if (
            !request.GetResources().SequenceEqual([resource])
            || !principal.GetResources().Contains(resource)
        )
        {
            return Deny(
                Errors.InvalidTarget,
                "The token must be requested for its registered resource."
            );
        }

        if (request.IsRefreshTokenGrantType() && request.Scope is not null)
        {
            principal.SetScopes(request.GetScopes());
        }

        return Results.SignIn(
            principal,
            authenticationScheme: OpenIddictServerAspNetCoreDefaults.AuthenticationScheme
        );
    }

    private static IResult Deny(string error, string description) =>
        Results.Forbid(
            new AuthenticationProperties(
                new Dictionary<string, string?>
                {
                    [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
                    [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
                }
            ),
            [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]
        );

    private static IResult Html(string body, int statusCode = StatusCodes.Status200OK) =>
        Results.Content(
            "<!doctype html><html lang=\"en\"><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Connect CookTime</title><style>body{font:17px system-ui;max-width:32rem;margin:3rem auto;padding:1rem}button,a{display:inline-block;border:1px solid #145da0;border-radius:6px;padding:12px;margin:8px 8px 8px 0;background:#eff6ff;color:#134b7f}button{font:inherit}button[value=allow],.return-to-client,button[type=submit]{background:#145da0;color:white}</style>"
                + body
                + "</html>",
            "text/html",
            statusCode: statusCode
        );
}
