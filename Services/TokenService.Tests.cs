using System;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

public class TestTokenService(params GoogleUser[] users) : TokenService(new ConfigurationManager
{
    ["JWT_ISSUER"] = "test",
    ["JWT_AUDIENCE"] = "website",
    ["JWT_SECRET"] = "session-test"
}, NullLogger<TokenService>.Instance)
{
    protected override Task<GoogleUser> GetUserById(int userId) =>
        Task.FromResult(users.FirstOrDefault(u => u.Id == userId));

    protected override Task<GoogleUser> GetUserByEmail(string email) =>
        Task.FromResult(users.FirstOrDefault(u => u.Email == email));
}

public class TokenServiceTests
{
    private const string Email = "shared@example.test";
    private readonly GoogleUser other = new() { Id = 1, Email = Email };

    [Test]
    public async Task SessionOpensItsOwnAccountWhenEmailsMatch()
    {
        var owner = new GoogleUser { Id = 2, Email = Email };
        var tokens = new TestTokenService(other, owner);
        var token = tokens.CreateToken(owner.Id, Email);
        Assert.That(tokens.TryGetSession(token, out var session), Is.True);
        Assert.That(await tokens.GetSessionUser(session), Is.SameAs(owner));
        Assert.That(tokens.GetEmailFromToken(token), Is.EqualTo(Email));
    }

    [Test]
    public async Task DeletedAccountDoesNotOpenAnotherAccountWithTheSameEmail()
    {
        var tokens = new TestTokenService(other);
        Assert.That(tokens.TryGetSession(tokens.CreateToken(2, Email), out var session), Is.True);
        Assert.That(await tokens.GetSessionUser(session), Is.Null);
    }

    [Test]
    public async Task OldSessionStillLooksUpByEmail()
    {
        var tokens = new TestTokenService(other);
        var key = new SymmetricSecurityKey(HMACSHA256.HashData("session-test"u8, "session-test"u8));
        var jwt = new JwtSecurityToken("test", "website", [new Claim("email", Email)],
            expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256));
        var token = new JwtSecurityTokenHandler().WriteToken(jwt);
        Assert.That(tokens.TryGetSession(token, out var session), Is.True);
        Assert.That(await tokens.GetSessionUser(session), Is.SameAs(other));
    }
}
