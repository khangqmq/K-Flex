using System.Net.Http.Headers;
using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Netflix.Modules.Identity;

namespace Netflix.Api;

internal sealed class AccessTokenHandler(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder, IdentityStore store, ProgressAuthorization progress) : AuthenticationHandler<AuthenticationSchemeOptions>(
        options, logger, encoder)
{
    public const string SchemeName = "Bearer";

    internal static byte[]? ReadTokenHash(HttpRequest request) =>
        AuthenticationHeaderValue.TryParse(request.Headers.Authorization, out var header) &&
        header.Scheme.Equals(SchemeName, StringComparison.OrdinalIgnoreCase)
            ? AccountToken.Hash(header.Parameter) : null;

    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (ReadTokenHash(Request) is not { } hash)
            return AuthenticateResult.NoResult();

        if (Context.GetEndpoint()?.Metadata.GetMetadata<PlaybackEndpoints.ProgressRoute>() is not null)
        {
            var reporter = await progress.Authenticate(hash, Context.RequestAborted);
            if (reporter is null)
                return AuthenticateResult.Fail("Invalid access token.");
            Context.Features.Set(reporter);
            return Success(reporter.AccountId, reporter.Role, reporter.EmailVerified);
        }

        var account = await store.Authenticate(hash, Context.RequestAborted);
        return account is null ? AuthenticateResult.Fail("Invalid access token.")
            : Success(account.Id, account.Role, account.EmailVerified);
    }

    private static AuthenticateResult Success(Guid accountId, string role, bool emailVerified)
    {
        var identity = new ClaimsIdentity([
            new Claim(ClaimTypes.NameIdentifier, accountId.ToString()),
            new Claim(ClaimTypes.Role, role),
            new Claim(AuthEndpoints.VerifiedEmailClaim, emailVerified ? "true" : "false")
        ], SchemeName);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), SchemeName));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = SchemeName;
        return base.HandleChallengeAsync(properties);
    }
}
