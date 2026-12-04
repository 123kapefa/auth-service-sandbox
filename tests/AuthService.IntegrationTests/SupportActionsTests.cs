using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core;
using AuthService.Core.Abstractions;
using AuthService.Core.Features.Events;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Events;
using AuthService.IntegrationTests.Infrastructure;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 16.2 и 16.3: поддержка в админке делает за человека то, что он делает сам, — меняет номер и отвязывает внешний вход. Права, подтверждение недавним входом,
/// проверка номера, занятость, «не себе», письмо, журнал, сессии, событие подписчикам, правило «последний способ». Подставные Keycloak, журнал и письма.
/// </summary>
public sealed class SupportActionsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string NEW_PHONE = "+7 (999) 000-00-42";
    private const string NEW_E164 = "+79990000042";
    private const string NEW_LOGIN = "79990000042";

    private static readonly DateTimeOffset s_created = new(2026, 12, 1, 9, 0, 0, TimeSpan.Zero);

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public SupportActionsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
        factory.AuditLog.Reset();
        factory.Notices.Reset();
        factory.Revocations.Reset();
        factory.SignIn.Reset();
        factory.Codes.Reset();
        factory.Subscriptions.Reset();
        _keycloak.Add(TestUser.Customer, [], email: "customer@sandbox.test", emailVerified: true);
        _keycloak.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
        _keycloak.Add(TestUser.ManagerInManagerMode, [AuthModes.MANAGER]);
        _keycloak.AddSession(TestUser.Customer, "s-1", "sandbox-bff");
        _keycloak.AddSession(TestUser.Customer, "s-2", "sandbox-bff");
        _keycloak.Add(AppAdmin, []);
        _keycloak.SetAppRoles(AppAdmin, FakeIdentityAdmin.MANAGER_1C, "admin");
    }

    // ---------- 16.2: смена номера ----------

    [Fact]
    public async Task ChangePhone_Done_LoginAndPhoneChanged_CardReturned()
    {
        JsonElement card = await CardAsync(await ChangePhoneAsync(NEW_PHONE));

        Assert.Equal(NEW_LOGIN, card.GetProperty("username").GetString());
        Assert.Equal(NEW_E164, card.GetProperty("phone").GetString());
        IdentityUser user = (await _keycloak.GetUserAsync(TestUser.Customer.Id, default)).Value;
        Assert.Equal(NEW_LOGIN, user.Username);
        Assert.Equal(NEW_E164, user.Phone);
        Assert.Equal("+79990000001", user.PreviousPhone);
        Assert.NotNull(user.PhoneChangedAt);
        Assert.Equal((TestUser.Customer.Id, NEW_LOGIN), Assert.Single(_keycloak.UsernameChanges));
    }

    [Theory]
    [InlineData("89990000042")]
    [InlineData("9990000042")]
    [InlineData("+7 999 000-00-42")]
    public async Task ChangePhone_AnyCommonForm_SameE164(string input)
    {
        JsonElement card = await CardAsync(await ChangePhoneAsync(input));

        Assert.Equal(NEW_E164, card.GetProperty("phone").GetString());
    }

    [Theory]
    [InlineData(null, "value.is.required")]
    [InlineData("", "value.is.required")]
    [InlineData("abc", "invalid.format")]
    [InlineData("12345", "invalid.format")]
    [InlineData("+7999000004212345678", "invalid.format")]
    [InlineData("customer@sandbox.test", "invalid.format")]
    [InlineData("+7 999 000 00 42 00000000000000000000", "length.is.invalid")] // длиннее 32 символов — до разбора номера
    public async Task ChangePhone_Invalid_BadRequest_NothingChanged(string? phone, string code)
    {
        await AssertErrorAsync(await ChangePhoneAsync(phone), HttpStatusCode.BadRequest, code);

        Assert.Empty(_keycloak.UsernameChanges);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task ChangePhone_WrongLengthForCountry_BadRequest_NothingChanged()
    {
        // Беларусь: 9 цифр после 375, здесь на одну меньше — для общих границ E.164 это ещё номер, для таблицы стран — уже нет.
        await AssertErrorAsync(await ChangePhoneAsync("+375 29 123-45-6"), HttpStatusCode.BadRequest, "invalid.format");

        Assert.Empty(_keycloak.UsernameChanges);
    }

    [Fact]
    public async Task ChangePhone_CountryOutsideProjectCodes_Conflict_NothingChanged()
    {
        // По умолчанию коды проекта идут только на «7»: подтвердить белорусский номер нечем — как у человека на странице смены номера.
        await AssertErrorAsync(await ChangePhoneAsync("+375 29 123-45-67"), HttpStatusCode.Conflict, "users.phone_country_not_allowed");

        Assert.Empty(_keycloak.UsernameChanges);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task ChangePhone_CountryAddedToProjectCodes_Allowed()
    {
        _factory.Codes.Current = FakeProjectCodes.Default with { Countries = ["7", "375"] };

        JsonElement card = await CardAsync(await ChangePhoneAsync("+375 29 123-45-67"));

        Assert.Equal("+375291234567", card.GetProperty("phone").GetString());
    }

    [Fact]
    public async Task ChangePhone_CodesPluginUnavailable_CheckSkipped()
    {
        _factory.Codes.ReadFailure = IdentityProviderErrors.Unavailable();

        Assert.Equal(HttpStatusCode.OK, (await ChangePhoneAsync("+375 29 123-45-67")).StatusCode);
    }

    [Fact]
    public async Task ChangePhone_SameAsCurrent_Conflict()
    {
        await AssertErrorAsync(await ChangePhoneAsync("89990000001"), HttpStatusCode.Conflict, "users.phone_same");

        Assert.Empty(_keycloak.UsernameChanges);
    }

    [Fact]
    public async Task ChangePhone_TakenByAnotherLogin_Conflict_NothingChanged()
    {
        await AssertErrorAsync(await ChangePhoneAsync(TestUser.ManagerInManagerMode.Phone), HttpStatusCode.Conflict, "users.phone_taken");

        Assert.Empty(_keycloak.UsernameChanges);
        Assert.Empty(_factory.AuditLog.Entries);
        Assert.Empty(_factory.Notices.PhoneChanges);
        Assert.Empty(_keycloak.Logouts);
    }

    [Fact]
    public async Task ChangePhone_TakenByPhoneAttributeOfEmailAccount_Conflict()
    {
        // Аккаунт входит по почте: номер лежит только в атрибуте phone.
        var emailAccount = new TestUser("по почте", Guid.NewGuid(), "+79990000077", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);
        _keycloak.Add(emailAccount, [], email: "other@sandbox.test");
        await _keycloak.UpdateUserAsync(emailAccount.Id, new UserChanges(null, new Dictionary<string, string?> { ["phone"] = "+79990000077" }, "other@sandbox.test"), default);

        await AssertErrorAsync(await ChangePhoneAsync("+79990000077"), HttpStatusCode.Conflict, "users.phone_taken");
    }

    [Fact]
    public async Task ChangePhone_EmailLoginAccount_OnlyAttributeChanges_LoginStaysEmail()
    {
        var emailAccount = new TestUser("по почте", Guid.NewGuid(), "+79990000077", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);
        _keycloak.Add(emailAccount, [], email: "other@sandbox.test", emailVerified: true);
        await _keycloak.UpdateUserAsync(emailAccount.Id, new UserChanges(null, new Dictionary<string, string?> { ["phone"] = "+79990000077" }, "other@sandbox.test"), default);
        _keycloak.UsernameChanges.Clear();

        JsonElement card = await CardAsync(await ChangePhoneAsync(NEW_PHONE, userId: emailAccount.Id));

        Assert.Equal("other@sandbox.test", card.GetProperty("username").GetString());
        Assert.Equal(NEW_E164, card.GetProperty("phone").GetString());
        Assert.Empty(_keycloak.UsernameChanges);
    }

    [Fact]
    public async Task ChangePhone_Twice_TooOften_Conflict()
    {
        await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        await AssertErrorAsync(await ChangePhoneAsync("+79990000043"), HttpStatusCode.Conflict, "users.phone_too_often");

        Assert.Single(_keycloak.UsernameChanges);
    }

    [Fact]
    public async Task ChangePhone_PersonChangedItLongAgo_Allowed()
    {
        _keycloak.SetPhoneChanged(TestUser.Customer, "+79990000099", "+79990000001", DateTimeOffset.UtcNow.AddDays(-2));

        Assert.Equal(HttpStatusCode.OK, (await ChangePhoneAsync(NEW_PHONE)).StatusCode);
    }

    [Fact]
    public async Task ChangePhone_Own_Forbidden_SelfSignIn()
    {
        await AssertErrorAsync(
            await ChangePhoneAsync(NEW_PHONE, userId: TestUser.AdminInAdminMode.Id),
            HttpStatusCode.Forbidden,
            "users.self_sign_in");

        Assert.Empty(_keycloak.UsernameChanges);
    }

    [Fact]
    public async Task ChangePhone_OldLogin_ReauthenticationRequired_NothingChanged()
    {
        await AssertErrorAsync(
            await ChangePhoneAsync(NEW_PHONE, loggedInAgo: TimeSpan.FromMinutes(10)),
            HttpStatusCode.Forbidden,
            "auth.reauthentication_required");

        Assert.Empty(_keycloak.UsernameChanges);
        Assert.Empty(_keycloak.Logouts);
    }

    [Fact]
    public async Task ChangePhone_UnknownUser_NotFound() =>
        await AssertErrorAsync(await ChangePhoneAsync(NEW_PHONE, userId: Guid.NewGuid()), HttpStatusCode.NotFound, "users.not_found");

    [Theory]
    [MemberData(nameof(NotProjectAdmins))]
    public async Task ChangePhone_NotProjectAdmin_Forbidden(string callerName)
    {
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangePhoneAsync(NEW_PHONE, caller: Caller(callerName))).StatusCode);
        Assert.Empty(_keycloak.UsernameChanges);
    }

    [Fact]
    public async Task ChangePhone_Done_EmailSent_NewPhoneMasked_NoFullPhoneInNotice()
    {
        await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        (Guid user, string masked) = Assert.Single(_factory.Notices.PhoneChanges);
        Assert.Equal(TestUser.Customer.Id, user);
        Assert.Equal("+7 *** ***-**-42", masked);
        Assert.DoesNotContain(NEW_LOGIN, masked, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangePhone_NoVerifiedEmail_ChangedWithoutNotice_JournalSaysSo()
    {
        _keycloak.Add(TestUser.Customer, [], email: "customer@sandbox.test"); // почта не подтверждена

        Assert.Equal(HttpStatusCode.OK, (await ChangePhoneAsync(NEW_PHONE)).StatusCode);

        Assert.Empty(_factory.Notices.PhoneChanges);
        Assert.Equal("no_email", ChangesOf(Assert.Single(_factory.AuditLog.Entries)).GetProperty("notice").GetString());
    }

    [Fact]
    public async Task ChangePhone_NoEmailAtAll_ChangedWithoutNotice()
    {
        _keycloak.Add(TestUser.Customer, []);

        Assert.Equal(HttpStatusCode.OK, (await ChangePhoneAsync(NEW_PHONE)).StatusCode);

        Assert.Empty(_factory.Notices.PhoneChanges);
        Assert.Equal("no_email", ChangesOf(Assert.Single(_factory.AuditLog.Entries)).GetProperty("notice").GetString());
    }

    [Fact]
    public async Task ChangePhone_NoticeFails_StillChanged_JournalSaysFailed()
    {
        _factory.Notices.Failure = IdentityProviderErrors.Unavailable();

        Assert.Equal(HttpStatusCode.OK, (await ChangePhoneAsync(NEW_PHONE)).StatusCode);

        Assert.Equal(NEW_LOGIN, (await _keycloak.GetUserAsync(TestUser.Customer.Id, default)).Value.Username);
        Assert.Equal("failed", ChangesOf(Assert.Single(_factory.AuditLog.Entries)).GetProperty("notice").GetString());
    }

    [Fact]
    public async Task ChangePhone_NoticeSaysNone_JournalSaysFailed()
    {
        _factory.Notices.PhoneChangeOutcome = "none";

        Assert.Equal(HttpStatusCode.OK, (await ChangePhoneAsync(NEW_PHONE)).StatusCode);

        Assert.Equal("failed", ChangesOf(Assert.Single(_factory.AuditLog.Entries)).GetProperty("notice").GetString());
    }

    [Fact]
    public async Task ChangePhone_Done_Audited_OldAndNewPhone_ByAdmin()
    {
        await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal(AuditActions.USER_PHONE_CHANGED, entry.Action);
        Assert.Equal(TestUser.Customer.Id, entry.ObjectId);
        Assert.Equal(TestUser.AdminInAdminMode.Id, entry.ActorId);
        JsonElement changes = ChangesOf(entry);
        Assert.Equal("+79990000001", changes.GetProperty("phone").GetProperty("old").GetString());
        Assert.Equal(NEW_E164, changes.GetProperty("phone").GetProperty("new").GetString());
        Assert.Equal("support", changes.GetProperty("source").GetString());
        Assert.Equal("email", changes.GetProperty("notice").GetString());
    }

    [Fact]
    public async Task ChangePhone_Done_AllSessionsEnded_TokensRevoked()
    {
        await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        Assert.Equal(TestUser.Customer.Id, Assert.Single(_keycloak.Logouts));
        Assert.True(_factory.Revocations.HasUser(TestUser.Customer.Id));
        Assert.True(_factory.Revocations.HasSession("s-1"));
        Assert.True(_factory.Revocations.HasSession("s-2"));
    }

    [Fact]
    public async Task ChangePhone_Done_QueuesPhoneChangedEvent_SourceSupport()
    {
        EventSubscription subscription = Subscribe();

        await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        OutboxEvent queued = Assert.Single(_factory.AuditLog.Events);
        Assert.Equal(EventTypes.USER_PHONE_CHANGED, queued.Type);
        JsonElement payload = JsonDocument.Parse(queued.PayloadJson).RootElement;
        Assert.Equal(subscription.Id, payload.GetProperty("subscriptionId").GetGuid());
        Assert.Equal(TestUser.Customer.Id, payload.GetProperty("userId").GetGuid());
        Assert.Equal("support", payload.GetProperty("data").GetProperty("source").GetString());
        Assert.Equal(NEW_E164, payload.GetProperty("data").GetProperty("phone").GetProperty("new").GetString());
    }

    [Fact]
    public async Task ChangePhone_Done_NoPhoneInLogsOrMetricTags()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        Assert.True(metrics.Sum("support_actions", ("action", "phone_change"), ("result", "ok")) >= 1);
        Assert.True(metrics.Sum("support_notices", ("result", "email")) >= 1);
        Assert.All(metrics.TagValues("support_actions"), value => Assert.DoesNotContain("7999", value, StringComparison.Ordinal));
        Assert.All(
            _factory.Logs.Entries,
            entry =>
            {
                Assert.DoesNotContain(NEW_LOGIN, entry.Everything, StringComparison.Ordinal);
                Assert.DoesNotContain("79990000001", entry.Everything, StringComparison.Ordinal);
            });
    }

    [Fact]
    public async Task ChangePhone_Refused_CountedAsRefused()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        await ChangePhoneAsync("89990000001");

        Assert.True(metrics.Sum("support_actions", ("action", "phone_change"), ("result", "refused")) >= 1);
    }


    [Fact]
    public async Task ChangePhone_Done_ResponseSaysNoticeSent_SessionsEnded()
    {
        JsonElement response = await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        Assert.Equal("email", response.GetProperty("notice").GetString());
        Assert.True(response.GetProperty("sessionsEnded").GetBoolean());
    }

    [Theory]
    [InlineData("89990000042", "79990000042")] // российский формат: 8 → 7
    [InlineData("81312345678", "71312345678")] // и у иностранного на «8» — так же, как у плагина (PhoneNormalizer): известное совпадение, а не расхождение
    public async Task ChangePhone_EightPrefix_SameAsPlugin(string input, string expectedLogin)
    {
        JsonElement card = await CardAsync(await ChangePhoneAsync(input));

        Assert.Equal(expectedLogin, card.GetProperty("username").GetString());
    }

    [Fact]
    public async Task ChangePhone_StaffTarget_Forbidden_NothingChanged()
    {
        await AssertErrorAsync(await ChangePhoneAsync(NEW_PHONE, userId: TestUser.ManagerInManagerMode.Id), HttpStatusCode.Forbidden, "users.staff_forbidden");

        Assert.Empty(_keycloak.UsernameChanges);
        Assert.Empty(_factory.AuditLog.Entries);
        Assert.Empty(_factory.Notices.PhoneChanges);
        Assert.Empty(_keycloak.Logouts);
    }

    [Fact]
    public async Task ChangePhone_StaffTarget_MessageSaysWhatToDoInstead()
    {
        HttpResponseMessage response = await ChangePhoneAsync(NEW_PHONE, userId: TestUser.ManagerInManagerMode.Id);

        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string? message = body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("message").GetString();
        Assert.Contains("кабинете", message, StringComparison.Ordinal);
        Assert.Contains("Keycloak", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangePhone_TooOften_MessageSaysHowToFixMistake()
    {
        await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        HttpResponseMessage response = await ChangePhoneAsync("+79990000043");

        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        string? message = body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("message").GetString();
        Assert.Contains("после", message, StringComparison.Ordinal);
        Assert.Contains("с ошибкой", message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ChangePhone_KeycloakConflictOnLogin_PhoneTaken_CountedAsRefused()
    {
        // Номер заняли между проверкой и записью: Keycloak отвечает 409 — это «номер занят», а не сбой сервера входа.
        _keycloak.UsernameUpdateFailure = IdentityProviderErrors.UsernameTaken();
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        await AssertErrorAsync(await ChangePhoneAsync(NEW_PHONE), HttpStatusCode.Conflict, "users.phone_taken");

        Assert.Empty(_factory.AuditLog.Entries);
        Assert.Empty(_keycloak.Logouts);
        Assert.True(metrics.Sum("support_actions", ("action", "phone_change"), ("result", "refused")) >= 1);
        Assert.Equal(0, metrics.Sum("support_actions", ("action", "phone_change"), ("result", "error")));
    }

    [Fact]
    public async Task ChangePhone_SessionsNotEnded_StillSuccess_ResponseAndJournalSayNo()
    {
        _keycloak.LogoutFailure = IdentityProviderErrors.Unavailable();
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        JsonElement response = await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        Assert.False(response.GetProperty("sessionsEnded").GetBoolean());
        Assert.Equal(NEW_LOGIN, response.GetProperty("user").GetProperty("username").GetString());
        Assert.Equal(NEW_LOGIN, (await _keycloak.GetUserAsync(TestUser.Customer.Id, default)).Value.Username);
        Assert.False(ChangesOf(Assert.Single(_factory.AuditLog.Entries)).GetProperty("sessionsEnded").GetBoolean());
        Assert.True(metrics.Sum("support_actions", ("action", "phone_change"), ("result", "partial")) >= 1);
    }

    [Fact]
    public async Task ChangePhone_ResponseSaysNoEmail_WhenEmailNotConfirmed()
    {
        _keycloak.Add(TestUser.Customer, [], email: "customer@sandbox.test"); // почта не подтверждена

        JsonElement response = await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        Assert.Equal("no_email", response.GetProperty("notice").GetString());
    }

    [Fact]
    public async Task ChangePhone_ResponseSaysNoticeFailed()
    {
        _factory.Notices.Failure = IdentityProviderErrors.Unavailable();

        JsonElement response = await ResultAsync(await ChangePhoneAsync(NEW_PHONE));

        Assert.Equal("failed", response.GetProperty("notice").GetString());
    }

    // ---------- 16.3: отвязка внешнего входа ----------

    [Fact]
    public async Task Unlink_Done_Removed_Notified_Audited_AllSessionsEnded()
    {
        _keycloak.Link(TestUser.Customer, "yandex", "esia");

        JsonElement response = await ResultAsync(await UnlinkAsync("yandex"));

        Assert.Equal("email", response.GetProperty("notice").GetString());
        Assert.True(response.GetProperty("sessionsEnded").GetBoolean());
        Assert.Equal(["esia"], [.. response.GetProperty("methods").GetProperty("linkedProviders").EnumerateArray().Select(item => item.GetString()!)]);
        Assert.Equal((TestUser.Customer.Id, "yandex"), Assert.Single(_keycloak.Unlinked));
        Assert.Equal((TestUser.Customer.Id, new SignInMethodNotice("unlinked", "yandex")), Assert.Single(_factory.Notices.Sent));
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal(AuditActions.USER_EXTERNAL_LOGIN_UNLINKED, entry.Action);
        Assert.Equal(TestUser.AdminInAdminMode.Id, entry.ActorId);
        Assert.Equal("yandex", ChangesOf(entry).GetProperty("provider").GetString());
        Assert.Equal("support", ChangesOf(entry).GetProperty("source").GetString());
        Assert.Equal("email", ChangesOf(entry).GetProperty("notice").GetString());
        Assert.Equal(TestUser.Customer.Id, Assert.Single(_keycloak.Logouts));
        Assert.True(_factory.Revocations.HasSession("s-1"));
        Assert.True(_factory.Revocations.HasSession("s-2"));
    }

    [Fact]
    public async Task Unlink_LastMethod_Conflict_NothingUnlinked_NoSessionsEnded()
    {
        // Свои способы выключены (при включённой 2FA) — держится только на Яндекс ID: правило то же, что в кабинете.
        AllOwnDisabledWithAuthenticator();
        _keycloak.Link(TestUser.Customer, "yandex");

        await AssertErrorAsync(await UnlinkAsync("yandex"), HttpStatusCode.Conflict, "sign_in_methods.last_method");

        Assert.Empty(_keycloak.Unlinked);
        Assert.Empty(_factory.Notices.Sent);
        Assert.Empty(_factory.AuditLog.Entries);
        Assert.Empty(_keycloak.Logouts);
    }

    [Fact]
    public async Task Unlink_OtherProviderOffInProject_LastMethod()
    {
        // Госуслуги привязаны, но в проекте выключены: войти ими нельзя — Яндекс ID последний.
        AllOwnDisabledWithAuthenticator();
        _keycloak.Link(TestUser.Customer, "yandex", "esia");
        Dictionary<string, ProjectSignInMethod> methods = new(FakeProjectSignIn.Default().Methods, StringComparer.Ordinal)
        {
            [ProjectSignInRules.ESIA] = new(ProjectSignInRules.OFF, Configured: true),
        };
        _factory.SignIn.Current = FakeProjectSignIn.Default() with { Methods = methods };

        await AssertErrorAsync(await UnlinkAsync("yandex"), HttpStatusCode.Conflict, "sign_in_methods.last_method");
    }

    [Fact]
    public async Task Unlink_NotLinked_NotFound() =>
        await AssertErrorAsync(await UnlinkAsync("yandex"), HttpStatusCode.NotFound, "sign_in_methods.not_linked");

    [Fact]
    public async Task Unlink_Own_Forbidden()
    {
        _keycloak.Link(TestUser.AdminInAdminMode, "yandex");

        await AssertErrorAsync(
            await UnlinkAsync("yandex", userId: TestUser.AdminInAdminMode.Id),
            HttpStatusCode.Forbidden,
            "users.self_sign_in");

        Assert.Empty(_keycloak.Unlinked);
    }

    [Fact]
    public async Task Unlink_OldLogin_ReauthenticationRequired()
    {
        _keycloak.Link(TestUser.Customer, "yandex");

        await AssertErrorAsync(
            await UnlinkAsync("yandex", loggedInAgo: TimeSpan.FromMinutes(10)),
            HttpStatusCode.Forbidden,
            "auth.reauthentication_required");

        Assert.Empty(_keycloak.Unlinked);
    }

    [Fact]
    public async Task Unlink_UnknownUser_NotFound() =>
        await AssertErrorAsync(await UnlinkAsync("yandex", userId: Guid.NewGuid()), HttpStatusCode.NotFound, "users.not_found");

    [Theory]
    [MemberData(nameof(NotProjectAdmins))]
    public async Task Unlink_NotProjectAdmin_Forbidden(string callerName)
    {
        _keycloak.Link(TestUser.Customer, "yandex");

        Assert.Equal(HttpStatusCode.Forbidden, (await UnlinkAsync("yandex", caller: Caller(callerName))).StatusCode);
        Assert.Empty(_keycloak.Unlinked);
    }

    [Fact]
    public async Task Unlink_NoEmail_StillDone_NoticeGoesToPhone()
    {
        _keycloak.Add(TestUser.Customer, []);
        _keycloak.Link(TestUser.Customer, "yandex");

        Assert.Equal(HttpStatusCode.OK, (await UnlinkAsync("yandex")).StatusCode);

        Assert.Single(_keycloak.Unlinked);
        Assert.Single(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Unlink_NoticeFails_StillDone_JournalSaysFailed()
    {
        _keycloak.Link(TestUser.Customer, "yandex");
        _factory.Notices.Failure = IdentityProviderErrors.Unavailable();

        Assert.Equal(HttpStatusCode.OK, (await UnlinkAsync("yandex")).StatusCode);

        Assert.Single(_keycloak.Unlinked);
        Assert.Equal("failed", ChangesOf(Assert.Single(_factory.AuditLog.Entries)).GetProperty("notice").GetString());
    }


    [Fact]
    public async Task Unlink_OtherProviderOnInProject_Allowed_ProjectSsoKeepsSignIn()
    {
        // Свои способы выключены, но Госуслуги привязаны и включены в проекте (SSO проекта): после отвязки Яндекс ID войти есть чем.
        AllOwnDisabledWithAuthenticator();
        _keycloak.Link(TestUser.Customer, "yandex", "esia");

        JsonElement response = await ResultAsync(await UnlinkAsync("yandex"));

        Assert.Equal(["esia"], [.. response.GetProperty("methods").GetProperty("linkedProviders").EnumerateArray().Select(item => item.GetString()!)]);
    }

    [Fact]
    public async Task Unlink_SessionsNotEnded_StillSuccess_ResponseAndJournalSayNo()
    {
        _keycloak.Link(TestUser.Customer, "yandex");
        _keycloak.LogoutFailure = IdentityProviderErrors.Unavailable();
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);

        JsonElement response = await ResultAsync(await UnlinkAsync("yandex"));

        Assert.False(response.GetProperty("sessionsEnded").GetBoolean());
        Assert.Single(_keycloak.Unlinked);
        Assert.False(ChangesOf(Assert.Single(_factory.AuditLog.Entries)).GetProperty("sessionsEnded").GetBoolean());
        Assert.True(metrics.Sum("support_actions", ("action", "external_unlink"), ("result", "partial")) >= 1);
    }

    [Fact]
    public async Task Unlink_NoticeFails_ResponseSaysFailed()
    {
        _keycloak.Link(TestUser.Customer, "yandex");
        _factory.Notices.Failure = IdentityProviderErrors.Unavailable();

        JsonElement response = await ResultAsync(await UnlinkAsync("yandex"));

        Assert.Equal("failed", response.GetProperty("notice").GetString());
    }

    [Fact]
    public async Task Unlink_Metrics_OkAndRefused()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        _keycloak.Link(TestUser.Customer, "yandex");

        await UnlinkAsync("esia"); // не привязан
        await UnlinkAsync("yandex");

        Assert.True(metrics.Sum("support_actions", ("action", "external_unlink"), ("result", "refused")) >= 1);
        Assert.True(metrics.Sum("support_actions", ("action", "external_unlink"), ("result", "ok")) >= 1);
    }

    public static TheoryData<string> NotProjectAdmins => new() { nameof(TestUser.ManagerInManagerMode), nameof(TestUser.AdminInCustomerMode), nameof(TestUser.Customer), "appAdmin" };

    private static TestUser Caller(string name) => name switch
    {
        nameof(TestUser.ManagerInManagerMode) => TestUser.ManagerInManagerMode,
        nameof(TestUser.AdminInCustomerMode) => TestUser.AdminInCustomerMode,
        nameof(TestUser.Customer) => TestUser.Customer,
        _ => AppAdmin,
    };

    // В sandbox-api — обычный покупатель, в «Менеджере 1С» — admin (свои права: управление ролями приложения, но не аккаунтами).
    private static TestUser AppAdmin { get; } = new("админ 1С", Guid.NewGuid(), "+79990000007", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);

    private void AllOwnDisabledWithAuthenticator()
    {
        _keycloak.AddCredential(TestUser.Customer, new UserCredential("otp-1", Credentials.OTP, null, s_created));
        _keycloak.AddCredential(TestUser.Customer, new UserCredential("recovery-1", Credentials.RECOVERY_CODES, null, s_created));
        _keycloak.SetDisabledSignInMethods(TestUser.Customer, "password,phone-code,email-code");
    }

    private static JsonElement ChangesOf(AuditEntry entry) => JsonDocument.Parse(entry.Changes).RootElement.Clone();

    private EventSubscription Subscribe()
    {
        EventSubscription subscription = EventSubscription.Create("Профили", "https://hooks.example.test/events", [], null, "protected", s_created, null);
        _factory.Subscriptions.AddAsync(subscription, CancellationToken.None).GetAwaiter().GetResult();
        return subscription;
    }

    private async Task<HttpResponseMessage> ChangePhoneAsync(string? phone, Guid? userId = null, TimeSpan? loggedInAgo = null, TestUser? caller = null)
    {
        using HttpClient client = _factory.CreateClientFor(caller ?? TestUser.AdminInAdminMode, DateTimeOffset.UtcNow - (loggedInAgo ?? TimeSpan.Zero));
        return await client.PutAsJsonAsync(new Uri($"/auth/admin/users/{userId ?? TestUser.Customer.Id}/phone", UriKind.Relative), new { phone });
    }

    private async Task<HttpResponseMessage> UnlinkAsync(string provider, Guid? userId = null, TimeSpan? loggedInAgo = null, TestUser? caller = null)
    {
        using HttpClient client = _factory.CreateClientFor(caller ?? TestUser.AdminInAdminMode, DateTimeOffset.UtcNow - (loggedInAgo ?? TimeSpan.Zero));
        return await client.DeleteAsync(new Uri($"/auth/admin/users/{userId ?? TestUser.Customer.Id}/external-logins/{provider}", UriKind.Relative));
    }

    private static async Task<JsonElement> CardAsync(HttpResponseMessage response) => (await ResultAsync(response)).GetProperty("user");

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("result").Clone();
    }

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        Assert.Equal(status, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(code, body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString());
    }
}
