using System;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Coflnet.Sky.Commands.Shared;

/// <summary>
/// Handles creation and validation of custom tokens
/// </summary>
public class TokenService
{
    private IConfiguration config;
    private ILogger<TokenService> logger;

    public TokenService(IConfiguration config, ILogger<TokenService> logger)
    {
        this.config = config;
        this.logger = logger;
    }

    /// <summary>
    /// Creates a new token for the given user
    /// </summary>
    /// <param name="userId">The account ID</param>
    /// <param name="email">The account email</param>
    /// <returns>The token</returns>
    public string CreateToken(int userId, string email)
    {
        SigningCredentials creds = GetCreds();
        var randomTokenId = Guid.NewGuid().ToString();

        var token = new JwtSecurityToken(
            issuer: config["JWT_ISSUER"],
            audience: config["JWT_AUDIENCE"],
            claims: [
                new Claim("userId", userId.ToString(CultureInfo.InvariantCulture)),
                new Claim("email", email),
                new Claim("tokenId", randomTokenId)
            ],
            expires: DateTime.Now.AddDays(7),
            signingCredentials: creds);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private SigningCredentials GetCreds()
    {
        var seed = System.Text.Encoding.UTF8.GetBytes(config["JWT_SECRET"] ?? throw new Exception("JWT_SECRET environment variable not set"));
        var hmac = new System.Security.Cryptography.HMACSHA256(seed);
        var key = new SymmetricSecurityKey(hmac.ComputeHash(seed));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        return creds;
    }

    /// <summary>
    /// Validates the given token
    /// </summary>
    /// <param name="token">The token to validate</param>
    /// <returns>The claims of the token</returns>
    /// <exception cref="SecurityTokenException">Thrown if the token is invalid</exception>
    public ClaimsPrincipal ValidateToken(string token)
    {
        token = NormalizeToken(token);
        var creds = GetCreds();

        var validationParameters = new TokenValidationParameters
        {
            ValidateIssuerSigningKey = true,
            IssuerSigningKey = creds.Key,
            ValidateIssuer = true,
            ValidIssuer = config["JWT_ISSUER"],
            ValidateAudience = true,
            ValidAudience = config["JWT_AUDIENCE"],
            ValidateLifetime = true,
            ClockSkew = TimeSpan.Zero
        };

        var handler = new JwtSecurityTokenHandler();
        var principal = handler.ValidateToken(token, validationParameters, out var validatedToken);

        return principal;
    }

    /// <summary>
    /// Gets the email of the user from the token
    /// </summary>
    /// <param name="token">The token to get the email from</param>
    /// <returns>The email of the user</returns>
    /// <exception cref="SecurityTokenException">Thrown if the token is invalid</exception>
    public string GetEmailFromToken(string token)
    {
        var email = GetEmail(ValidateToken(token));
        if (string.IsNullOrWhiteSpace(email))
            throw new SecurityTokenException("Token does not contain an email claim");
        return email;
    }

    private static string GetEmail(ClaimsPrincipal session) =>
        session.FindFirst(c => c.Type == "email" || c.Type == ClaimTypes.Email)?.Value;

    /// <summary>
    /// Checks whether the token is a valid session issued by <see cref="CreateToken"/>
    /// </summary>
    public bool TryGetSession(string token, out ClaimsPrincipal session)
    {
        try
        {
            session = ValidateToken(token);
            if (session.FindFirst("userId") != null || !string.IsNullOrWhiteSpace(GetEmail(session)))
                return true;
        }
        catch (SecurityTokenMalformedException)
        {
            logger.LogDebug("Malformed session token");
        }
        catch (Exception e) when (e is SecurityTokenException or ArgumentException)
        {
        }
        session = null;
        return false;
    }

    /// <summary>
    /// Loads the account the session was issued for, null if it no longer exists
    /// </summary>
    public Task<GoogleUser> GetSessionUser(ClaimsPrincipal session)
    {
        var id = session.FindFirst("userId");
        if (id != null)
            return GetUserById(int.Parse(id.Value, CultureInfo.InvariantCulture));

        // Sessions issued before userId existed. Delete 8 days after the last old issuer is gone.
        return GetUserByEmail(GetEmail(session));
    }

    protected virtual async Task<GoogleUser> GetUserById(int userId)
    {
        using var context = new HypixelContext();
        return await context.Users.FindAsync(userId);
    }

    protected virtual Task<GoogleUser> GetUserByEmail(string email) => UserService.Instance.GetUserByEmail(email);

    private static string NormalizeToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return token;
        if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return token["Bearer ".Length..].Trim();
        return token.Trim();
    }
}
