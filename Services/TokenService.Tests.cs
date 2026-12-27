using System;
using System.Collections.Generic;
using System.IdentityModel.Tokens.Jwt;
using System.Linq;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using Coflnet.Sky.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.IdentityModel.Tokens;
using NUnit.Framework;

namespace Coflnet.Sky.Commands.Shared;

/// <summary>
/// Issues and reads real signed sessions for accounts held in memory, also used by the tests of the services
/// </summary>
public class InMemoryTokenService : TokenService
{
    public const string SharedEmail = "shared@example.com";
    private static readonly byte[] Secret = Encoding.UTF8.GetBytes("session-test-secret");
    private readonly List<GoogleUser> users;

    public InMemoryTokenService(params GoogleUser[] users) : base(CreateConfig(), NullLogger<TokenService>.Instance)
    {
        this.users = users.ToList();
    }

    public static GoogleUser User(int id, string email = SharedEmail) =>
        new() { Id = id, Email = email, GoogleId = "subject-" + id, CreatedAt = new DateTime(2026, 1, 1) };

    /// <summary>A session as issued before the user id was added</summary>
    public static string OldToken(string email = SharedEmail) =>
        SignedToken(new Claim("email", email), new Claim("tokenId", "old"));

    public static string TokenWithIds(params string[] ids) =>
        SignedToken(ids.Select(id => new Claim("userId", id)).Prepend(new Claim("email", SharedEmail)).ToArray());

    protected override Task<GoogleUser> FindUserById(int userId) =>
        Task.FromResult(users.FirstOrDefault(u => u.Id == userId));

    protected override Task<List<GoogleUser>> FindUsersByEmail(string email) =>
        Task.FromResult(users.Where(u => u.Email == email).Take(2).ToList());

    private static string SignedToken(params Claim[] claims)
    {
        using var hmac = new HMACSHA256(Secret);
        var key = new SymmetricSecurityKey(hmac.ComputeHash(Secret));
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken("sky-test", "website", claims,
            expires: DateTime.UtcNow.AddHours(1),
            signingCredentials: new SigningCredentials(key, SecurityAlgorithms.HmacSha256)));
    }

    private static IConfiguration CreateConfig() => new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
    {
        ["JWT_ISSUER"] = "sky-test",
        ["JWT_AUDIENCE"] = "website",
        ["JWT_SECRET"] = Encoding.UTF8.GetString(Secret)
    }).Build();
}

public class TokenServiceTests
{
    private readonly InMemoryTokenService shared = new(InMemoryTokenService.User(1), InMemoryTokenService.User(2));

    [TestCase(1)]
    [TestCase(2)]
    public async Task NewTokenOpensItsOwnAccountWhenTheEmailIsShared(int id)
    {
        Assert.That((await Load(shared, shared.CreateToken(id, InMemoryTokenService.SharedEmail))).Id, Is.EqualTo(id));
    }

    [Test]
    public async Task NewTokenOfDeletedAccountDoesNotOpenAnotherWithTheSameEmail()
    {
        Assert.That(await Load(shared, shared.CreateToken(3, InMemoryTokenService.SharedEmail)), Is.Null);
    }

    [Test]
    public void NewTokenKeepsTheEmailForOlderReaders()
    {
        Assert.That(shared.GetEmailFromToken(shared.CreateToken(2, "a@example.com")), Is.EqualTo("a@example.com"));
    }

    [Test]
    public async Task OldTokenOpensTheOnlyAccountWithItsEmail()
    {
        var service = new InMemoryTokenService(InMemoryTokenService.User(1, "other@example.com"), InMemoryTokenService.User(2));

        Assert.That((await Load(service, InMemoryTokenService.OldToken())).Id, Is.EqualTo(2));
        Assert.That(await Load(service, InMemoryTokenService.OldToken("unknown@example.com")), Is.Null);
    }

    [Test]
    public void OldTokenIsRefusedWhenTheEmailIsShared()
    {
        AssertRefused(shared, InMemoryTokenService.OldToken());
    }

    [TestCase("")]
    [TestCase(" ")]
    [TestCase("0")]
    [TestCase("-1")]
    [TestCase("+1")]
    [TestCase(" 1")]
    [TestCase("1.0")]
    [TestCase("abc")]
    [TestCase("2147483648")]
    [TestCase("1", "1")]
    public void MalformedIdIsRefusedInsteadOfUsingTheEmail(params string[] ids)
    {
        AssertRefused(new InMemoryTokenService(InMemoryTokenService.User(1)), InMemoryTokenService.TokenWithIds(ids));
    }

    [Test]
    public void TokenWithoutAnAccountIsNotIssued()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => shared.CreateToken(0, InMemoryTokenService.SharedEmail));
    }

    private static Task<GoogleUser> Load(TokenService service, string token)
    {
        Assert.That(service.TryGetSession(token, out var session), Is.True);
        return service.GetSessionUser(session);
    }

    private static void AssertRefused(TokenService service, string token)
    {
        var error = Assert.ThrowsAsync<CoflnetException>(() => Load(service, token));
        Assert.That(error.Slug, Is.EqualTo("invalid_token"));
    }
}
