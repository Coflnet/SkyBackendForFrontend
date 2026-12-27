using System;
using System.Collections.Generic;
using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace Coflnet.Sky.Commands.Shared;

/// <summary>
/// Handles creation and validation of custom tokens
/// </summary>
public class TokenService
{
    private const string UserIdClaim = "userId";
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
    /// <param name="userId">The numeric id of the account the token opens</param>
    /// <param name="email">The email of the user, read by the website and by services not yet reading the id</param>
    /// <returns>The token</returns>
    public string CreateToken(int userId, string email)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(userId);
        SigningCredentials creds = GetCreds();
        var randomTokenId = Guid.NewGuid().ToString();

        var token = new JwtSecurityToken(
            issuer: config["JWT_ISSUER"],
            audience: config["JWT_AUDIENCE"],
            claims: new[]
            {
                new Claim("email", email),
                new Claim("tokenId", randomTokenId),
                new Claim(UserIdClaim, userId.ToString(CultureInfo.InvariantCulture))
            },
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
        return GetEmail(ValidateToken(token))
            ?? throw new SecurityTokenException("Token does not contain an email claim");
    }

    /// <summary>
    /// Checks whether the given token is a valid session issued by <see cref="CreateToken"/>
    /// </summary>
    /// <param name="token">The token to check</param>
    /// <param name="session">The claims to pass to <see cref="GetSessionUser"/></param>
    /// <returns>True if the token is a valid session, false for any other token</returns>
    public bool TryGetSession(string token, out ClaimsPrincipal session)
    {
        session = null;
        try
        {
            session = ValidateToken(token);
            return true;
        }
        catch (SecurityTokenMalformedException)
        {
            logger.LogDebug("Malformed session token");
            return false;
        }
        catch (SecurityTokenException)
        {
            return false;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>
    /// Loads the account a session belongs to
    /// </summary>
    /// <param name="session">The claims from <see cref="TryGetSession"/></param>
    /// <returns>The account, null if it does not exist</returns>
    /// <exception cref="CoflnetException">Thrown if the session does not name exactly one account</exception>
    public async Task<GoogleUser> GetSessionUser(ClaimsPrincipal session)
    {
        var ids = session.FindAll(UserIdClaim).ToList();
        if (ids.Count > 0)
            return await FindUserById(ParseUserId(ids));

        // sessions issued before the id was added only name the email, which is not unique
        var email = GetEmail(session) ?? throw InvalidSession();
        var users = await FindUsersByEmail(email);
        if (users.Count > 1)
            throw InvalidSession();
        return users.FirstOrDefault();
    }

    /// <summary>
    /// Loads the account with the given id
    /// </summary>
    protected virtual async Task<GoogleUser> FindUserById(int userId)
    {
        using var context = new HypixelContext();
        return await context.Users.FirstOrDefaultAsync(u => u.Id == userId);
    }

    /// <summary>
    /// Loads the accounts with the given email, at most two as that is enough to know it is ambiguous
    /// </summary>
    protected virtual async Task<List<GoogleUser>> FindUsersByEmail(string email)
    {
        using var context = new HypixelContext();
        return await context.Users.Where(u => u.Email == email).Take(2).ToListAsync();
    }

    private static int ParseUserId(List<Claim> ids)
    {
        if (ids.Count == 1
            && int.TryParse(ids[0].Value, NumberStyles.None, CultureInfo.InvariantCulture, out var userId)
            && userId > 0)
            return userId;
        throw InvalidSession();
    }

    private static string GetEmail(ClaimsPrincipal session)
    {
        var email = session.FindFirst(c => c.Type == "email" || c.Type == ClaimTypes.Email)?.Value;
        return string.IsNullOrWhiteSpace(email) ? null : email;
    }

    private static CoflnetException InvalidSession() =>
        new("invalid_token", "This login does not clearly belong to one account, please sign in with Google again");

    private static string NormalizeToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
            return token;
        if (token.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return token["Bearer ".Length..].Trim();
        return token.Trim();
    }
}
