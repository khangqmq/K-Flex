using System.ComponentModel.DataAnnotations;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;
using Netflix.Api.Contracts.Identity;
using Netflix.Modules.Activity;
using Netflix.Modules.Billing;
using Netflix.Modules.Identity;
using Npgsql;
using StackExchange.Redis;

namespace Netflix.Api;

internal static class AuthEndpoints
{
    internal const string Path = "/api/auth";
    private const string RefreshCookie = "__Secure-kflex-refresh";
    private const int AccessSeconds = 600;
    private static readonly TimeSpan AccessLifetime = TimeSpan.FromSeconds(AccessSeconds);
    private static readonly TimeSpan RememberedLifetime = TimeSpan.FromDays(30);
    private static readonly PasswordHasher<string> Hasher = new(
        Options.Create(new PasswordHasherOptions { IterationCount = 210_000 }));
    private static readonly string MissingAccountHash = Hasher.HashPassword("", AccountToken.Create());
    internal const string VerifiedEmailClaim = "email_verified";
    internal const string VerifiedEmailPolicy = "verified-email";
    private const string ResetRequested = "If an account exists for that email, a password reset link will be sent.";
    private const string InvalidCredentials = "Invalid email or password.";
    private static readonly string RateLimitScript = ReadRateLimitScript();

    public static void MapAuth(this WebApplication app)
    {
        var group = app.MapGroup(Path).WithMetadata(new RequestSizeLimitAttribute(8192));
        group.MapPost("/register", Register);
        group.MapPost("/login", Login);
        group.MapPost("/refresh", Refresh);
        group.MapPost("/logout", Logout);
        group.MapPost("/logout-all", LogoutAll).RequireAuthorization();
        group.MapPost("/verify-email", VerifyEmail);
        group.MapPost("/resend-verification", ResendVerification).RequireAuthorization();
        group.MapPost("/forgot-password", ForgotPassword);
        group.MapPost("/reset-password", ResetPassword);
        group.MapPost("/account/delete", DeleteAccount).RequireAuthorization();
        group.MapGet("/me", (ClaimsPrincipal user) => Results.Ok(new
        {
            id = user.FindFirstValue(ClaimTypes.NameIdentifier),
            role = user.FindFirstValue(ClaimTypes.Role),
            emailVerified = user.HasClaim(VerifiedEmailClaim, "true")
        })).RequireAuthorization();
        app.MapGet("/api/billing/upgrade-eligibility", () => Results.NoContent())
            .RequireAuthorization(VerifiedEmailPolicy);
    }

    private static async Task<IResult> Register(RegisterRequest request, HttpContext context, IdentityStore store,
        IConnectionMultiplexer redis, CancellationToken cancellation)
    {
        var email = NormalizeEmailInput(request.Email);
        if (!Valid(request) || email is null || request.ProfileName.Any(char.IsControl))
            return Results.Problem(statusCode: 400, title: "Enter a valid email, password and profile name.");
        if (await LimitAttempts(context, redis, "register", email) is { } limited)
            return limited;

        await store.CreateAccount(email, Hasher.HashPassword(email, request.Password), request.ProfileName, "viewer",
            cancellation);
        return Results.Json(new RegisterResponse(), statusCode: StatusCodes.Status202Accepted);
    }

    private static async Task<IResult> Login(LoginRequest request, HttpContext context, IdentityStore store,
        IConnectionMultiplexer redis, CancellationToken cancellation)
    {
        var email = NormalizeEmailInput(request.Email);
        if (!Valid(request) || email is null)
            return Results.Problem(statusCode: 401, title: InvalidCredentials);
        if (await LimitAttempts(context, redis, "login", email) is { } limited)
            return limited;

        var account = await store.FindCredentials(email, cancellation);
        var verification = Hasher.VerifyHashedPassword(email, account?.PasswordHash ?? MissingAccountHash, request.Password);
        if (account is null || verification == PasswordVerificationResult.Failed)
            return Results.Problem(statusCode: 401, title: InvalidCredentials);

        var accessToken = AccountToken.Create();
        var refreshToken = AccountToken.Create();
        var lifetime = request.RememberMe ? RememberedLifetime : TimeSpan.FromHours(24);
        if (!await store.OpenSession(account.Id, account.PasswordHash, AccountToken.Hash(refreshToken)!,
            AccountToken.Hash(accessToken)!, lifetime,
            AccessLifetime, request.RememberMe, cancellation))
            return Results.Problem(statusCode: 401, title: InvalidCredentials);
        var options = CookieSettings();
        if (request.RememberMe)
            options.MaxAge = lifetime;
        context.Response.Cookies.Append(RefreshCookie, refreshToken, options);
        return AccessResponse(accessToken, account.Id, account.Role);
    }

    private static async Task<IResult> Refresh(HttpContext context, IdentityStore store, CancellationToken cancellation)
    {
        var request = context.Request;
        if (!request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (AccountToken.Hash(request.Cookies[RefreshCookie]) is not { } refreshHash)
            return Results.Unauthorized();

        var accessToken = AccountToken.Create();
        var replacement = AccountToken.Create();
        var session = await store.RefreshSession(refreshHash, AccountToken.Hash(replacement)!,
            AccountToken.Hash(accessToken)!, AccessLifetime, cancellation);
        if (session is null)
            return Results.Unauthorized();

        var options = CookieSettings();
        if (session.RememberMe)
        {
            var remaining = session.ExpiresAt - DateTime.UtcNow;
            options.MaxAge = remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero;
        }
        context.Response.Cookies.Append(RefreshCookie, replacement, options);
        return AccessResponse(accessToken, session.AccountId, session.Role);
    }

    private static async Task<IResult> LogoutAll(HttpContext context, IdentityStore store, CancellationToken cancellation)
    {
        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        var accountId = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (AccessTokenHandler.ReadTokenHash(context.Request) is not { } accessHash ||
            !await store.RevokeAllSessions(accountId, accessHash, cancellation))
            return Results.Unauthorized();

        context.Response.Cookies.Delete(RefreshCookie, CookieSettings());
        return Results.NoContent();
    }

    private static async Task<IResult> Logout(HttpContext context, IdentityStore store, CancellationToken cancellation)
    {
        if (!context.Request.HasJsonContentType())
            return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        if (AccountToken.Hash(context.Request.Cookies[RefreshCookie]) is { } refreshHash)
            await store.RevokeSession(refreshHash, cancellation);
        context.Response.Cookies.Delete(RefreshCookie, CookieSettings());
        return Results.NoContent();
    }

    private static async Task<IResult?> LimitAttempts(HttpContext context, IConnectionMultiplexer redis, string action,
        string identityKey)
    {
        var database = redis.GetDatabase();
        var ip = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        var digest = Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(identityKey.ToUpperInvariant())));
        var delay = (int)await database.ScriptEvaluateAsync(RateLimitScript,
            [$"auth:{action}:ip:{ip}", $"auth:{action}:email:{digest}"]);
        if (delay == 0)
            return null;

        context.Response.Headers.RetryAfter = delay.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.Problem(statusCode: 429, title: "Too many attempts. Try again later.");
    }

    private sealed record DeleteAccountRequest(string? Password);
    private sealed record VerifyEmailRequest(string? Token);
    private sealed record ForgotPasswordRequest(string? Email);
    private sealed record ResetPasswordRequest(string? Token, string? Password);

    private static async Task<IResult> ResendVerification(HttpContext context, AccountEmailStore mail,
        IConnectionMultiplexer redis, CancellationToken cancellation)
    {
        var accountId = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (context.User.HasClaim(VerifiedEmailClaim, "true"))
            return Results.Accepted(value: new { message = "Your email is already verified." });
        if (!await redis.GetDatabase().StringSetAsync($"auth:verify-resend:{accountId:N}", "1",
            TimeSpan.FromMinutes(1), when: When.NotExists))
        {
            context.Response.Headers.RetryAfter = "60";
            return Results.Problem(statusCode: 429, title: "Wait one minute before requesting another email.");
        }
        await mail.EnqueueVerification(accountId, cancellation);
        return Results.Accepted(value: new { message = "Check your inbox for a verification link." });
    }

    private static async Task<IResult> ForgotPassword(ForgotPasswordRequest request, HttpContext context,
        AccountEmailStore mail, IConnectionMultiplexer redis, CancellationToken cancellation)
    {
        var email = NormalizeEmailInput(request.Email);
        if (email is not null && new EmailAddressAttribute().IsValid(email) &&
            await LimitAttempts(context, redis, "forgot", email) is null)
        {
            await mail.EnqueueReset(email, cancellation);
        }
        return Results.Accepted(value: new { message = ResetRequested });
    }

    private static async Task<IResult> VerifyEmail(VerifyEmailRequest request, HttpContext context,
        AccountEmailStore mail, IConnectionMultiplexer redis, CancellationToken cancellation)
    {
        if (AccountToken.Hash(request.Token) is not { } hash)
            return InvalidEmailLink();
        if (await LimitAttempts(context, redis, "verify", Convert.ToHexString(hash)) is { } limited)
            return limited;
        return await mail.Consume(hash, AccountEmailStore.Verify, null, cancellation)
            ? Results.NoContent() : InvalidEmailLink();
    }

    private static async Task<IResult> ResetPassword(ResetPasswordRequest request, HttpContext context,
        AccountEmailStore mail, IConnectionMultiplexer redis, CancellationToken cancellation)
    {
        if (AccountToken.Hash(request.Token) is not { } hash)
            return InvalidEmailLink();
        if (request.Password is not { Length: >= 12 and <= 128 } password || string.IsNullOrWhiteSpace(password))
            return Results.Problem(statusCode: 400, title: "Enter a password with 12 to 128 characters.");
        if (await LimitAttempts(context, redis, "reset", Convert.ToHexString(hash)) is { } limited)
            return limited;
        if (!await mail.Consume(hash, AccountEmailStore.Reset, Hasher.HashPassword("", password), cancellation))
            return InvalidEmailLink();
        return Results.NoContent();
    }

    private static IResult InvalidEmailLink() =>
        Results.Problem(statusCode: 400, title: "This link is invalid, expired, or already used.");

    private static async Task<IResult> DeleteAccount(DeleteAccountRequest request, HttpContext context,
        NpgsqlDataSource database, IdentityStore identity, ProfileStore profiles, ActivityStore activity,
        SubscriptionStore subscriptions, ISubscriptionCancellation provider, IConnectionMultiplexer redis,
        CancellationToken cancellation)
    {
        if (request.Password is not { Length: > 0 and <= 128 } password)
            return Results.Problem(statusCode: 400, title: "Enter your current password.");

        var accountId = Guid.Parse(context.User.FindFirstValue(ClaimTypes.NameIdentifier)!);
        if (await LimitAttempts(context, redis, "delete", accountId.ToString("N")) is { } limited)
            return limited;

        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        var hash = await identity.LockPasswordHashAsync(transaction, accountId, cancellation);
        if (hash is null)
            return Results.NotFound();
        if (Hasher.VerifyHashedPassword("", hash, password) == PasswordVerificationResult.Failed)
            return Results.Problem(statusCode: 403, title: "The password is incorrect.");

        var subscription = await subscriptions.LockAsync(transaction, accountId, cancellation);
        if (subscription is { NeedsCancellation: true } && !await provider.CancelAsync(subscription, cancellation))
            return Results.Problem(statusCode: 503, title: "Subscription cancellation could not be confirmed. Try again.");

        // Finish local deletion even if the browser disconnects after cancellation.
        using var completion = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        cancellation = completion.Token;
        var clearCookie = AccountToken.Hash(context.Request.Cookies[RefreshCookie]) is { } cookieHash &&
            await identity.OwnsRefreshTokenAsync(transaction, accountId, cookieHash, cancellation);
        foreach (var profile in await profiles.List(accountId, transaction, cancellation))
        {
            if (await profiles.LockProfile(transaction, accountId, profile.Id, deleting: true, cancellation))
                await activity.DeleteProfileData(transaction, profile.Id, cancellation);
        }
        await subscriptions.DeleteAsync(transaction, accountId, cancellation);
        await identity.DeleteAccountAsync(transaction, accountId, cancellation);
        await transaction.CommitAsync(cancellation);
        if (clearCookie)
            context.Response.Cookies.Delete(RefreshCookie, CookieSettings());
        return Results.NoContent();
    }

    private static string ReadRateLimitScript()
    {
        using var script = typeof(AuthEndpoints).Assembly.GetManifestResourceStream("AuthRateLimit.lua")
            ?? throw new InvalidOperationException("Missing embedded rate limit script.");
        using var reader = new StreamReader(script);
        return reader.ReadToEnd();
    }

    internal static async Task<int> CreateAdmin(IServiceProvider services, string[] args)
    {
        if (args.Length != 2 || NormalizeEmailInput(args[1]) is not { } email ||
            !Validator.TryValidateValue(email, new ValidationContext(email), null, [new EmailAddressAttribute()]))
        {
            Console.Error.WriteLine("Usage: create-admin <email> (password supplied on stdin)");
            return 1;
        }

        if (!Console.IsInputRedirected)
        {
            Console.Error.WriteLine("Supply the password on stdin.");
            return 1;
        }
        var password = await Console.In.ReadLineAsync();
        if (password is null || password.Length is < 12 or > 128 || string.IsNullOrWhiteSpace(password))
        {
            Console.Error.WriteLine("Password must have 12–128 characters.");
            return 1;
        }

        var store = services.GetRequiredService<IdentityStore>();
        if (!await store.CreateAccount(email, Hasher.HashPassword(email, password), "Admin", "admin", CancellationToken.None))
        {
            Console.Error.WriteLine("Could not create admin. Choose an email that is not in use.");
            return 1;
        }
        Console.WriteLine("Admin account created.");
        return 0;
    }

    private static bool Valid(object request) =>
        Validator.TryValidateObject(request, new ValidationContext(request), null, validateAllProperties: true);

    private static string? NormalizeEmailInput(string? email)
    {
        var trimmed = email?.Trim();
        return trimmed is { Length: > 0 and <= 254 } && !trimmed.Any(char.IsWhiteSpace) && !trimmed.Any(char.IsControl)
            ? trimmed
            : null;
    }

    private static IResult AccessResponse(string accessToken, Guid accountId, string role) =>
        Results.Ok(new { accessToken, expiresIn = AccessSeconds, accountId, role });

    private static CookieOptions CookieSettings() => new()
    {
        HttpOnly = true,
        Secure = true,
        SameSite = SameSiteMode.Strict,
        Path = Path
    };

}
