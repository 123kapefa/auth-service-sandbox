using System.Text.Json;
using AuthService.Contracts.Admin;
using AuthService.Core.Features.Auth.Cookies;
using AuthService.Core.Features.Auth.ReturnUrls;
using AuthService.Core.Features.Invitations;
using AuthService.Domain.Invitations;
using FluentValidation.Results;
using Microsoft.Extensions.Options;
using Xunit;

namespace AuthService.UnitTests;

/// <summary>14.7: токен и хеш, приведение адреса, состояние по сроку, проверка запроса, параметр в адресе возврата, состояние входа.</summary>
public sealed class InvitationTests
{
    private static readonly DateTimeOffset s_now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void NewToken_IsLongRandomAndSafeInUrl()
    {
        string[] tokens = [.. Enumerable.Range(0, 200).Select(_ => Invitation.NewToken())];

        Assert.Equal(200, tokens.Distinct(StringComparer.Ordinal).Count());
        Assert.All(tokens, token =>
        {
            Assert.Equal(43, token.Length); // 32 байта = 256 бит в base64url без «=»
            Assert.Matches("^[A-Za-z0-9_-]+$", token);
        });
    }

    [Fact]
    public void Hash_IsSha256Hex_NotTheToken()
    {
        string hash = Invitation.Hash("abc");

        Assert.Equal("ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad", hash);
        Assert.Equal(Invitation.TOKEN_HASH_LENGTH, hash.Length);
        Assert.NotEqual(Invitation.Hash("abc"), Invitation.Hash("abd"));
    }

    [Theory]
    [InlineData("phone", "+7 (999) 000-00-10", "79990000010")]
    [InlineData("phone", "8 999 000 00 10", "79990000010")]
    [InlineData("phone", "+44 20 7946 0958", "442079460958")]
    [InlineData("email", "  New.Staff@Example.COM ", "new.staff@example.com")]
    public void NormalizeAddress_BringsToOneForm(string channel, string address, string expected)
    {
        InvitationChannel parsed = channel == "email" ? InvitationChannel.Email : InvitationChannel.Phone;

        Assert.Equal(expected, Invitation.NormalizeAddress(parsed, address));
    }

    [Fact]
    public void StatusAt_PendingPastExpiry_IsExpired_OthersKeepTheirs()
    {
        Invitation invitation = Invitation.Create(s_now, "app", ["role"], InvitationChannel.Email, "a@example.com", Invitation.Hash("t"), TimeSpan.FromDays(7), null, null);

        Assert.Equal(InvitationStatus.Pending, invitation.StatusAt(s_now.AddDays(6)));
        Assert.Equal(InvitationStatus.Expired, invitation.StatusAt(s_now.AddDays(7)));
        Assert.Equal(InvitationStatus.Expired, invitation.StatusAt(s_now.AddYears(1)));
    }

    [Fact]
    public void Create_WithoutRoles_Throws() =>
        Assert.Throws<ArgumentException>(() => Invitation.Create(s_now, "app", [], InvitationChannel.Email, "a@example.com", Invitation.Hash("t"), TimeSpan.FromDays(1), null, null));

    [Fact]
    public void DefaultLifetime_IsSevenDays_Max30() =>
        Assert.Equal((7, 30), (new InvitationOptions().DefaultDays, new InvitationOptions().MaxDays));

    [Theory]
    [InlineData("email", "a@example.com", new[] { "operator" }, null, true)]
    [InlineData("EMAIL", "a@example.com", new[] { "operator" }, 30, true)]
    [InlineData("phone", "+7 999 000-00-10", new[] { "operator" }, 1, true)]
    [InlineData("phone", "89990000010", new[] { "operator" }, null, true)]
    [InlineData("sms", "+79990000010", new[] { "operator" }, null, false)]
    [InlineData(null, "a@example.com", new[] { "operator" }, null, false)]
    [InlineData("email", null, new[] { "operator" }, null, false)]
    [InlineData("email", "a@example.com", new string[0], null, false)]
    [InlineData("email", "a@example.com", new[] { " " }, null, false)]
    [InlineData("email", "a@example.com", new[] { "operator" }, 0, false)]
    [InlineData("email", "a@example.com", new[] { "operator" }, 31, false)]
    [InlineData("email", "a b@example.com", new[] { "operator" }, null, false)]
    [InlineData("email", "a@example", new[] { "operator" }, null, false)]
    [InlineData("phone", "12345", new[] { "operator" }, null, false)]
    [InlineData("phone", "+7999000001012345678", new[] { "operator" }, null, false)]
    [InlineData("phone", "name@example.com", new[] { "operator" }, null, false)]
    public async Task Validator_AcceptsOnlyWellFormedRequests(string? channel, string? address, string[] roles, int? days, bool valid)
    {
        var validator = new CreateInvitationRequestValidator(Options.Create(new InvitationOptions()));

        ValidationResult result = await validator.ValidateAsync(new CreateInvitationRequest(channel, address, roles, days));

        Assert.Equal(valid, result.IsValid);
    }

    [Fact]
    public async Task Validator_TooManyRoles_Rejected()
    {
        var validator = new CreateInvitationRequestValidator(Options.Create(new InvitationOptions()));
        string[] roles = [.. Enumerable.Range(0, Invitation.MAX_ROLES + 1).Select(i => $"role{i}")];

        Assert.False((await validator.ValidateAsync(new CreateInvitationRequest("email", "a@example.com", roles))).IsValid);
    }

    [Theory]
    [InlineData("/account/", "/account/?invitation=accepted")]
    [InlineData("/account/?tab=staff", "/account/?tab=staff&invitation=accepted")]
    [InlineData("/account/#top", "/account/?invitation=accepted#top")]
    [InlineData("/account/?invitation=hacked&tab=1", "/account/?tab=1&invitation=accepted")]
    public void ReturnQuery_SetsOwnParameter_ReplacingForgedOne(string returnTo, string expected) =>
        Assert.Equal(expected, ReturnQuery.With(returnTo, "invitation", "accepted"));

    [Fact]
    public void ReturnQuery_EscapesValue() =>
        Assert.Equal("/a?invitation_error=a%26b%3Dc", ReturnQuery.With("/a", "invitation_error", "a&b=c"));

    [Fact]
    public void LoginState_RoundTripsInvitationId_AndReadsOldCookieWithoutIt()
    {
        Guid id = Guid.CreateVersion7();
        LoginState state = new("s", "v", "/account/", null, id);

        LoginState? restored = JsonSerializer.Deserialize<LoginState>(JsonSerializer.Serialize(state));
        LoginState? old = JsonSerializer.Deserialize<LoginState>("""{"State":"s","CodeVerifier":"v","ReturnTo":"/","Action":null}""");

        Assert.Equal(id, restored!.InvitationId);
        Assert.Null(old!.InvitationId); // cookie, выданная до обновления, читается
    }
}
