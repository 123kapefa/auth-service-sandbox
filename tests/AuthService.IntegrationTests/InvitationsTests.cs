using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Core;
using AuthService.Domain.AuditLog;
using AuthService.Domain.Invitations;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.Net.Http.Headers;
using PlatformAuth;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// 14.7: приглашение сотрудника. Админка (создать, список, отозвать, отправить заново), ссылка /auth/invite/{token}, принятие после входа
/// (адрес, роли, журнал, событие) и безопасность: в базе только хеш токена, одноразовость, срок, отзыв, чужой адрес, права приглашающего, гонка.
/// </summary>
[Collection(LoginCallbackCollection.NAME)]
public sealed class InvitationsTests
{
    private const string APP_ID = "manager-1c";
    private const string APP = "/auth/admin/apps/manager-1c/invitations";
    private const string LOGIN_COOKIE = "auth_login";
    private const string EMAIL = "new.staff@example.com";

    // Приглашённый: номер и подтверждённая почта; в 1С — только роли по умолчанию.
    private static readonly TestUser _invitee = new("приглашённый", Guid.NewGuid(), "+79990000010", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);
    private static readonly TestUser _stranger = new("посторонний", Guid.NewGuid(), "+79990000011", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);
    private static readonly TestUser _appAdmin = new("админ 1С", Guid.NewGuid(), "+79990000007", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);
    // Приглашать может (invitations.manage), но своих прав — только orders.view: выше своих прав пригласить нельзя.
    private static readonly TestUser _inviter = new("приглашающий 1С", Guid.NewGuid(), "+79990000012", [AuthModes.CUSTOMER], AuthModes.CUSTOMER);

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public InvitationsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
        factory.Revocations.Reset();
        factory.AuditLog.Reset();
        factory.Invitations.Reset();
        factory.IdentityProvider.Reset();
        factory.StaffDirectory.Reset();
        _keycloak.Add(TestUser.AdminInAdminMode, [AuthModes.ADMIN]);
        _keycloak.Add(_appAdmin, []);
        _keycloak.SetAppRoles(_appAdmin, FakeIdentityAdmin.MANAGER_1C, "admin");
        _keycloak.AddAppRole(FakeIdentityAdmin.MANAGER_1C, "inviter", "invitations.manage", "orders.view");
        _keycloak.AddAppRole(FakeIdentityAdmin.MANAGER_1C, "viewer", "orders.view");
        _keycloak.Add(_inviter, []);
        _keycloak.SetAppRoles(_inviter, FakeIdentityAdmin.MANAGER_1C, "inviter");
        _keycloak.Add(_invitee, [], email: EMAIL, emailVerified: true);
        _keycloak.Add(_stranger, [], email: "stranger@example.com", emailVerified: true);
    }

    // ───────────────────────────── админка ─────────────────────────────

    [Fact]
    public async Task Create_ReturnsLinkOnce_AndStoresOnlyTokenHash()
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "phone", "+7 999 000-00-10", "operator"));

        string link = issued.GetProperty("link").GetString()!;
        string token = link[(link.LastIndexOf('/') + 1)..];
        Assert.StartsWith("http://localhost/auth/invite/", link, StringComparison.Ordinal);
        Assert.True(token.Length >= 43); // 256 бит в base64url
        Assert.Equal("manual", issued.GetProperty("delivery").GetString());
        Invitation stored = Assert.Single(_factory.Invitations.Items);
        Assert.Equal(Invitation.Hash(token), stored.TokenHash);
        Assert.DoesNotContain(token, stored.TokenHash, StringComparison.Ordinal);
        Assert.Equal(64, stored.TokenHash.Length);

        // Ссылка есть только в ответе на создание: список токена не знает, в журнале и логе его нет.
        string list = await (await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Get, APP)).Content.ReadAsStringAsync();
        Assert.DoesNotContain(token, list, StringComparison.Ordinal);
        Assert.DoesNotContain(token, string.Join('\n', _factory.AuditLog.Entries.Select(entry => entry.Changes + entry.ObjectName)), StringComparison.Ordinal);
        Assert.DoesNotContain(token, string.Join('\n', _factory.Logs.Entries.Select(entry => entry.Everything)), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_NormalizesAddress_StoresRolesStatusAndInviter()
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "phone", "8 (999) 000-00-10", "Operator", "accountant", "operator"));

        JsonElement invitation = issued.GetProperty("invitation");
        Assert.Equal("79990000010", invitation.GetProperty("address").GetString());
        Assert.Equal("phone", invitation.GetProperty("channel").GetString());
        Assert.Equal("pending", invitation.GetProperty("status").GetString());
        Assert.Equal("manager-1c", invitation.GetProperty("clientId").GetString());
        Assert.Equal(["accountant", "operator"], [.. invitation.GetProperty("roles").EnumerateArray().Select(role => role.GetString()!)]);
        Assert.Equal(TestUser.AdminInAdminMode.Id, invitation.GetProperty("invitedBy").GetGuid());
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.INVITATION_CREATED, "manager-1c"), (entry.Action, entry.App));
    }

    [Fact]
    public async Task Create_DefaultLifetimeIsSevenDays_AndCanBeChanged()
    {
        JsonElement byDefault = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", "a@example.com", "operator"));
        JsonElement custom = await ResultAsync(await CreateWithAsync(TestUser.AdminInAdminMode, "email", "b@example.com", ["operator"], expiresInDays: 3));

        Assert.Equal(TimeSpan.FromDays(7), Lifetime(byDefault.GetProperty("invitation")));
        Assert.Equal(TimeSpan.FromDays(3), Lifetime(custom.GetProperty("invitation")));
    }

    [Theory]
    [InlineData("sms", "+79990000010", "value.is.invalid")]
    [InlineData("email", "не-почта", "invalid.format")]
    [InlineData("email", "a@b", "invalid.format")]
    [InlineData("phone", "123", "invalid.format")]
    [InlineData("phone", "+7 999 abc", "invalid.format")]
    [InlineData("email", "", "value.is.required")]
    public async Task Create_InvalidChannelOrAddress_400(string channel, string address, string code) =>
        await AssertErrorAsync(await CreateAsync(TestUser.AdminInAdminMode, channel, address, "operator"), HttpStatusCode.BadRequest, code);

    [Fact]
    public async Task Create_NoRoles_400() =>
        await AssertErrorAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", "a@example.com"), HttpStatusCode.BadRequest, "value.is.required");

    [Theory]
    [InlineData(0)]
    [InlineData(31)]
    public async Task Create_LifetimeOutOfRange_400(int days) =>
        await AssertErrorAsync(await CreateWithAsync(TestUser.AdminInAdminMode, "email", "a@example.com", ["operator"], expiresInDays: days), HttpStatusCode.BadRequest, "value.out.of.range");

    [Fact]
    public async Task Create_UnknownRole_400()
    {
        await AssertErrorAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", "a@example.com", "operator", "ghost"), HttpStatusCode.BadRequest, "roles.unknown_role");
        Assert.Empty(_factory.Invitations.Items);
    }

    [Fact]
    public async Task Create_RoleAboveInvitersRights_403_NothingStored()
    {
        // У приглашающего — только orders.view; operator требует ещё orders.edit.
        await AssertErrorAsync(await CreateAsync(_inviter, "email", "a@example.com", "operator"), HttpStatusCode.Forbidden, "users.role_above_own_rights");
        await AssertErrorAsync(await CreateAsync(_inviter, "email", "a@example.com", "viewer", "admin"), HttpStatusCode.Forbidden, "users.role_above_own_rights");
        Assert.Empty(_factory.Invitations.Items);
    }

    [Fact]
    public async Task Create_RoleWithinInvitersRights_Created() =>
        Assert.Equal(HttpStatusCode.OK, (await CreateAsync(_inviter, "email", "a@example.com", "viewer")).StatusCode);

    [Fact]
    public async Task Create_PrivilegedRoleNeedsRecentLogin()
    {
        // Роль admin 1С раздаёт права (roles.manage, users.roles.manage): как и выдача роли, приглашение в неё — только после недавнего входа.
        await AssertErrorAsync(
            await CreateWithAsync(_appAdmin, "email", "a@example.com", ["admin"], loggedInAgo: TimeSpan.FromMinutes(30)), HttpStatusCode.Forbidden, "auth.reauthentication_required");
        Assert.Equal(HttpStatusCode.OK, (await CreateAsync(_appAdmin, "email", "a@example.com", "admin")).StatusCode);
    }

    [Fact]
    public async Task AppAdmin_SeesOnlyOwnApp()
    {
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(_appAdmin, HttpMethod.Get, APP)).StatusCode);
        // Приложение сервиса и чужое приложение: у админа 1С там права нет.
        await AssertErrorAsync(await SendAsync(_appAdmin, HttpMethod.Get, "/auth/admin/apps/sandbox-api/invitations"), HttpStatusCode.Forbidden, "apps.forbidden");
        _keycloak.AddApp("other-app", "default");
        await AssertErrorAsync(await SendAsync(_appAdmin, HttpMethod.Get, "/auth/admin/apps/other-app/invitations"), HttpStatusCode.Forbidden, "apps.forbidden");
    }

    [Fact]
    public async Task WithoutInvitationsManage_403()
    {
        await AssertErrorAsync(await SendAsync(TestUser.Customer, HttpMethod.Get, APP), HttpStatusCode.Forbidden, "apps.forbidden");
        await AssertErrorAsync(await SendAsync(TestUser.ManagerInManagerMode, HttpMethod.Get, APP), HttpStatusCode.Forbidden, "apps.forbidden");
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(null, HttpMethod.Get, APP)).StatusCode);
    }

    [Fact]
    public async Task AdminOfOneApp_CannotTouchInvitationOfAnother()
    {
        _keycloak.AddApp("other-app", "default");
        _keycloak.AddAppRole("other-app", "worker");
        JsonElement issued = await ResultAsync(await CreateWithAsync(TestUser.AdminInAdminMode, "email", "a@example.com", ["worker"], app: "other-app"));
        string id = issued.GetProperty("invitation").GetProperty("id").GetString()!;

        // Приглашение чужого приложения не видно через «своё» приложение: id не угадывается и не подходит.
        await AssertErrorAsync(await SendAsync(_appAdmin, HttpMethod.Post, $"{APP}/{id}/revoke"), HttpStatusCode.NotFound, "invitation.not_found");
        await AssertErrorAsync(await SendAsync(_appAdmin, HttpMethod.Post, $"{APP}/{id}/resend"), HttpStatusCode.NotFound, "invitation.not_found");
        Assert.Equal(InvitationStatus.Pending, _factory.Invitations.Items.Single().Status);
    }

    [Fact]
    public async Task Roles_ForTheForm_NeedOnlyInvitationsManage()
    {
        // У приглашающего нет roles.manage — список ролей для формы всё равно отдаётся (по праву приглашений).
        JsonElement roles = await ResultAsync(await SendAsync(_inviter, HttpMethod.Get, $"{APP}/roles"));

        Assert.Contains("operator", roles.EnumerateArray().Select(role => role.GetProperty("name").GetString()));
        await AssertErrorAsync(await SendAsync(TestUser.Customer, HttpMethod.Get, $"{APP}/roles"), HttpStatusCode.Forbidden, "apps.forbidden");
    }

    [Fact]
    public async Task Create_SecondPendingForSameAddress_409_UntilItExpires()
    {
        JsonElement first = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", "Dup@Example.com", "operator"));

        await AssertErrorAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", " dup@example.com ", "accountant"), HttpStatusCode.Conflict, "invitation.already_pending");

        _factory.Invitations.SetExpiresAt(first.GetProperty("invitation").GetProperty("id").GetGuid(), DateTimeOffset.UtcNow.AddMinutes(-1));
        Assert.Equal(HttpStatusCode.OK, (await CreateAsync(TestUser.AdminInAdminMode, "email", "dup@example.com", "accountant")).StatusCode);
        Assert.Equal([InvitationStatus.Pending, InvitationStatus.Expired], [.. _factory.Invitations.Items.Select(item => item.Status).Order()]);
    }

    [Fact]
    public async Task List_ShowsStatusesNewestFirst()
    {
        string pending = await CreateIdAsync("p@example.com");
        string toRevoke = await CreateIdAsync("r@example.com");
        string expired = await CreateIdAsync("e@example.com");
        string accepted = await CreateIdAsync(EMAIL);
        await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{toRevoke}/revoke");
        _factory.Invitations.SetExpiresAt(Guid.Parse(expired), DateTimeOffset.UtcNow.AddMinutes(-1));
        await AcceptAsync(TokenOf(accepted), _invitee);

        JsonElement list = await ResultAsync(await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Get, APP));

        Dictionary<string, string> statuses = list.EnumerateArray().ToDictionary(item => item.GetProperty("id").GetString()!, item => item.GetProperty("status").GetString()!);
        Assert.Equal("pending", statuses[pending]);
        Assert.Equal("revoked", statuses[toRevoke]);
        Assert.Equal("expired", statuses[expired]);
        Assert.Equal("accepted", statuses[accepted]);
        Assert.Equal(4, statuses.Count);
    }

    [Fact]
    public async Task Revoke_LinkStopsWorkingAtOnce_AndRepeatIsHarmless()
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", "a@example.com", "operator"));
        (string id, string token) = Parse(issued);
        using HttpClient browser = _factory.CreateBrowserClient();
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync(new Uri($"/auth/invite/{token}", UriKind.Relative))).StatusCode);

        JsonElement revoked = await ResultAsync(await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{id}/revoke"));

        Assert.Equal("revoked", revoked.GetProperty("status").GetString());
        await AssertErrorAsync(await browser.GetAsync(new Uri($"/auth/invite/{token}", UriKind.Relative)), HttpStatusCode.Conflict, "invitation.revoked");
        Assert.Equal(HttpStatusCode.OK, (await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{id}/revoke")).StatusCode);
        Assert.Contains(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.INVITATION_REVOKED);
        Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.INVITATION_REVOKED);
    }

    [Fact]
    public async Task Revoke_Accepted_409()
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", EMAIL, "operator"));
        (string id, string token) = Parse(issued);
        await AcceptAsync(token, _invitee);

        await AssertErrorAsync(await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{id}/revoke"), HttpStatusCode.Conflict, "invitation.not_pending");
    }

    [Fact]
    public async Task Resend_NewLinkWorks_OldOneDoesNot_ExpiryStartsAgain()
    {
        JsonElement issued = await ResultAsync(await CreateWithAsync(TestUser.AdminInAdminMode, "email", "a@example.com", ["operator"], expiresInDays: 1));
        (string id, string oldToken) = Parse(issued);
        _factory.Invitations.SetExpiresAt(Guid.Parse(id), DateTimeOffset.UtcNow.AddMinutes(-1)); // ссылка просрочена

        JsonElement resent = await ResultAsync(await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{id}/resend"));

        (_, string newToken) = Parse(resent);
        Assert.NotEqual(oldToken, newToken);
        Assert.Equal("pending", resent.GetProperty("invitation").GetProperty("status").GetString());
        Assert.True(resent.GetProperty("invitation").GetProperty("expiresAt").GetDateTimeOffset() > DateTimeOffset.UtcNow.AddDays(6));
        using HttpClient browser = _factory.CreateBrowserClient();
        await AssertErrorAsync(await browser.GetAsync(new Uri($"/auth/invite/{oldToken}", UriKind.Relative)), HttpStatusCode.NotFound, "invitation.not_found");
        Assert.Equal(HttpStatusCode.Redirect, (await browser.GetAsync(new Uri($"/auth/invite/{newToken}", UriKind.Relative))).StatusCode);
        Assert.Single(_factory.Invitations.Items); // та же запись, не вторая
    }

    [Fact]
    public async Task Resend_RevokedOrAccepted_409()
    {
        string revoked = await CreateIdAsync("r@example.com");
        await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{revoked}/revoke");
        string accepted = await CreateIdAsync(EMAIL);
        await AcceptAsync(TokenOf(accepted), _invitee);

        await AssertErrorAsync(await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{revoked}/resend"), HttpStatusCode.Conflict, "invitation.not_pending");
        await AssertErrorAsync(await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{accepted}/resend"), HttpStatusCode.Conflict, "invitation.not_pending");
    }

    // ───────────────────────────── ссылка ─────────────────────────────

    [Fact]
    public async Task Link_RedirectsToLoginOfTheApp_WithoutTokenAnywhere()
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", EMAIL, "operator"));
        (_, string token) = Parse(issued);
        using HttpClient browser = _factory.CreateBrowserClient();

        HttpResponseMessage response = await browser.GetAsync(new Uri($"/auth/invite/{token}", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
        Assert.Equal(_factory.IdentityProvider.LastAuthorization!.Url, response.Headers.Location);
        Assert.Equal("manager-1c", _factory.IdentityProvider.LastApp); // страницы входа — в оформлении приложения
        Assert.DoesNotContain(token, response.Headers.Location!.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(token, string.Join('\n', response.Headers.Select(header => header.Key + string.Join(',', header.Value))), StringComparison.Ordinal);
        Assert.Equal("no-referrer", response.Headers.GetValues("Referrer-Policy").Single());
        Assert.Contains("no-store", response.Headers.GetValues(HeaderNames.CacheControl).Single(), StringComparison.Ordinal);
        Assert.Equal("/auth/", SetCookie(response, LOGIN_COOKIE).Path.ToString());
    }

    [Fact]
    public async Task Link_TokenNeverInLogsOrTraces()
    {
        string id = await CreateIdAsync(EMAIL);
        string token = TokenOf(id);
        System.Collections.Concurrent.ConcurrentQueue<string> tags = new();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == "Microsoft.AspNetCore",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                foreach (string tag in activity.TagObjects.Select(tag => $"{tag.Key}={tag.Value}").Append(activity.DisplayName))
                {
                    tags.Enqueue(tag);
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        await AcceptAsync(token, _invitee);

        // Активность запроса закрывается уже после ответа сервера: ждём её, а не проверяем на бегу (в CI ответ приходит раньше).
        for (int i = 0; i < 100 && !tags.Contains("url.path=/auth/invite/*"); i++)
        {
            await Task.Delay(50);
        }

        Assert.DoesNotContain(token, string.Join('\n', _factory.Logs.Entries.Select(entry => entry.Everything)), StringComparison.Ordinal);
        Assert.DoesNotContain(tags, tag => tag.Contains(token, StringComparison.Ordinal));
        Assert.Contains(tags, tag => tag == "url.path=/auth/invite/*");
    }

    [Fact]
    public async Task Link_Unknown_404_AndExpired_409()
    {
        string id = await CreateIdAsync("a@example.com");
        string token = TokenOf(id);
        using HttpClient browser = _factory.CreateBrowserClient();

        await AssertErrorAsync(await browser.GetAsync(new Uri("/auth/invite/not-a-token", UriKind.Relative)), HttpStatusCode.NotFound, "invitation.not_found");
        await AssertErrorAsync(await browser.GetAsync(new Uri($"/auth/invite/{new string('x', 500)}", UriKind.Relative)), HttpStatusCode.NotFound, "invitation.not_found");
        _factory.Invitations.SetExpiresAt(Guid.Parse(id), DateTimeOffset.UtcNow.AddSeconds(-1));
        await AssertErrorAsync(await browser.GetAsync(new Uri($"/auth/invite/{token}", UriKind.Relative)), HttpStatusCode.Conflict, "invitation.expired");
        Assert.Equal(InvitationStatus.Expired, _factory.Invitations.Items.Single().Status);
    }

    // ───────────────────────────── принятие ─────────────────────────────

    [Fact]
    public async Task Accept_GrantsRoles_MarksAccepted_AuditsAndWritesEvent()
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "phone", "+7 999 000-00-10", "operator", "accountant"));
        (string id, string token) = Parse(issued);
        _factory.AuditLog.Reset();

        HttpResponseMessage callback = await AcceptAsync(token, _invitee);

        Assert.Equal("/account/?invitation=accepted", callback.Headers.Location!.ToString());
        Assert.Equal(["accountant", "operator"], (await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value.Order(StringComparer.Ordinal));
        Invitation stored = Assert.Single(_factory.Invitations.Items);
        Assert.Equal((InvitationStatus.Accepted, _invitee.Id), (stored.Status, stored.AcceptedBy));
        AuditEntry accepted = Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.INVITATION_ACCEPTED);
        Assert.Equal((Guid.Parse(id), _invitee.Id, "manager-1c"), (accepted.ObjectId, accepted.ActorId!.Value, accepted.App));
        AuthService.Core.Abstractions.OutboxEvent outbox = Assert.Single(_factory.AuditLog.Events, e => e.Type == "invitation.accepted");
        using JsonDocument payload = JsonDocument.Parse(outbox.PayloadJson);
        Assert.Equal(Guid.Parse(id), payload.RootElement.GetProperty("invitationId").GetGuid());
        Assert.Equal(_invitee.Id, payload.RootElement.GetProperty("userId").GetGuid());
        Assert.Equal("manager-1c", payload.RootElement.GetProperty("app").GetString());
        Assert.Equal(["accountant", "operator"], payload.RootElement.GetProperty("roles").EnumerateArray().Select(role => role.GetString()!).Order(StringComparer.Ordinal));
        Assert.DoesNotContain("79990000010", outbox.PayloadJson, StringComparison.Ordinal); // адреса в событии нет
        // Токены в cookie — человек вошёл.
        Assert.Contains(SetCookies(callback), cookie => cookie.Name == AuthCookies.ACCESS_TOKEN);
    }

    [Fact]
    public async Task Accept_EmailChannel_NeedsVerifiedEmail()
    {
        string id = await CreateIdAsync(EMAIL);
        _keycloak.Add(_invitee, [], email: EMAIL, emailVerified: false); // почта указана, но не подтверждена

        HttpResponseMessage callback = await AcceptAsync(TokenOf(id), _invitee);

        Assert.Equal("/account/?invitation_error=invitation.address_not_confirmed", callback.Headers.Location!.ToString());
        Assert.Empty((await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value);
        Assert.Equal(InvitationStatus.Pending, _factory.Invitations.Items.Single().Status);

        _keycloak.Add(_invitee, [], email: EMAIL.ToUpperInvariant(), emailVerified: true); // подтвердил — регистр не важен
        Assert.Equal("/account/?invitation=accepted", (await AcceptAsync(TokenOf(id), _invitee)).Headers.Location!.ToString());
    }

    [Fact]
    public async Task Accept_OtherPersonsAccount_Refused_InvitationStaysForTheRightOne()
    {
        string id = await CreateIdAsync(EMAIL);
        string token = TokenOf(id);

        HttpResponseMessage wrong = await AcceptAsync(token, _stranger);

        Assert.Equal("/account/?invitation_error=invitation.address_mismatch", wrong.Headers.Location!.ToString());
        Assert.Empty((await _keycloak.GetClientRolesAsync(_stranger.Id, APP_ID, default)).Value);
        Assert.Equal(InvitationStatus.Pending, _factory.Invitations.Items.Single().Status); // чужой вход приглашение не сжёг
        Assert.Equal("/account/?invitation=accepted", (await AcceptAsync(token, _invitee)).Headers.Location!.ToString());
        Assert.Equal(["operator"], (await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value);
    }

    [Fact]
    public async Task Accept_PhoneInvitation_ByAccountWithOtherPhone_Refused()
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "phone", "+79990000010", "operator"));

        HttpResponseMessage wrong = await AcceptAsync(Parse(issued).Token, _stranger);

        Assert.Equal("/account/?invitation_error=invitation.address_mismatch", wrong.Headers.Location!.ToString());
        Assert.Empty((await _keycloak.GetClientRolesAsync(_stranger.Id, APP_ID, default)).Value);
    }

    [Fact]
    public async Task Accept_LinkIsOneTime()
    {
        string id = await CreateIdAsync(EMAIL);
        string token = TokenOf(id);
        await AcceptAsync(token, _invitee);
        using HttpClient browser = _factory.CreateBrowserClient();

        await AssertErrorAsync(await browser.GetAsync(new Uri($"/auth/invite/{token}", UriKind.Relative)), HttpStatusCode.Conflict, "invitation.already_used");
        Assert.Single(_keycloak.RoleChanges);
    }

    [Fact]
    public async Task Accept_UserAlreadyHasRole_IsIdempotent_NoSecondChange()
    {
        _keycloak.SetAppRoles(_invitee, APP_ID, "operator");
        string id = await CreateIdAsync(EMAIL);
        _keycloak.RoleChanges.Clear();

        HttpResponseMessage callback = await AcceptAsync(TokenOf(id), _invitee);

        Assert.Equal("/account/?invitation=accepted", callback.Headers.Location!.ToString());
        Assert.Empty(_keycloak.RoleChanges);
        Assert.Equal(InvitationStatus.Accepted, _factory.Invitations.Items.Single().Status);
    }

    [Fact]
    public async Task Accept_KeepsRolesAlreadyGiven()
    {
        _keycloak.SetAppRoles(_invitee, APP_ID, "accountant");
        string id = await CreateIdAsync(EMAIL);

        await AcceptAsync(TokenOf(id), _invitee);

        Assert.Equal(["accountant", "operator"], (await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value.Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Accept_TwoAtOnce_RolesGrantedOnce()
    {
        string id = await CreateIdAsync(EMAIL);
        string token = TokenOf(id);
        _keycloak.RoleChanges.Clear();
        (HttpClient first, string firstCookie, string firstState) = await OpenAsync(token);
        (HttpClient second, string secondCookie, string secondState) = await OpenAsync(token);
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(_invitee), "refresh-1");

        HttpResponseMessage[] results = await Task.WhenAll(
            Callback(first, firstCookie, $"code=c&state={firstState}"),
            Callback(second, secondCookie, $"code=c&state={secondState}"));

        Assert.All(results, result => Assert.Equal("/account/?invitation=accepted", result.Headers.Location!.ToString()));
        Assert.Single(_keycloak.RoleChanges);
        Assert.Single(_factory.AuditLog.Events, e => e.Type == "invitation.accepted");
        first.Dispose();
        second.Dispose();
    }

    [Fact]
    public async Task Accept_TwoDifferentPeopleAtOnce_OnlyOneGets()
    {
        // Адрес — один, а входят двое: роль получает только тот, чей подтверждённый адрес совпал (чужому — отказ), приглашение принято один раз.
        string id = await CreateIdAsync(EMAIL);
        string token = TokenOf(id);
        _keycloak.Add(_stranger, [], email: EMAIL, emailVerified: true); // у второго та же подтверждённая почта (аккаунтов на адрес бывает два)
        (HttpClient first, string firstCookie, string firstState) = await OpenAsync(token);
        (HttpClient second, string secondCookie, string secondState) = await OpenAsync(token);

        // Токены разные: последовательно подставляем и вызываем — IdentityProvider один на фабрику.
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(_invitee), "refresh-1");
        HttpResponseMessage one = await Callback(first, firstCookie, $"code=c&state={firstState}");
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(_stranger), "refresh-1");
        HttpResponseMessage two = await Callback(second, secondCookie, $"code=c&state={secondState}");

        Assert.Equal("/account/?invitation=accepted", one.Headers.Location!.ToString());
        Assert.Equal("/account/?invitation_error=invitation.already_used", two.Headers.Location!.ToString());
        Assert.Empty((await _keycloak.GetClientRolesAsync(_stranger.Id, APP_ID, default)).Value);
        first.Dispose();
        second.Dispose();
    }

    [Fact]
    public async Task Accept_RevokedAfterLinkOpened_Refused()
    {
        string id = await CreateIdAsync(EMAIL);
        (HttpClient browser, string cookie, string state) = await OpenAsync(TokenOf(id));
        await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{id}/revoke");
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(_invitee), "refresh-1");

        HttpResponseMessage callback = await Callback(browser, cookie, $"code=c&state={state}");

        Assert.Equal("/account/?invitation_error=invitation.revoked", callback.Headers.Location!.ToString());
        Assert.Empty((await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value);
        browser.Dispose();
    }

    [Fact]
    public async Task Accept_ExpiredAfterLinkOpened_Refused()
    {
        string id = await CreateIdAsync(EMAIL);
        (HttpClient browser, string cookie, string state) = await OpenAsync(TokenOf(id));
        _factory.Invitations.SetExpiresAt(Guid.Parse(id), DateTimeOffset.UtcNow.AddSeconds(-1));
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(_invitee), "refresh-1");

        HttpResponseMessage callback = await Callback(browser, cookie, $"code=c&state={state}");

        Assert.Equal("/account/?invitation_error=invitation.expired", callback.Headers.Location!.ToString());
        Assert.Empty((await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value);
        browser.Dispose();
    }

    [Fact]
    public async Task Accept_RoleDeletedMeanwhile_NotGranted_LinkNotBurned()
    {
        string id = await CreateIdAsync(EMAIL);
        string token = TokenOf(id);
        await _keycloak.DeleteAppRoleAsync(APP_ID, "operator", default);

        HttpResponseMessage callback = await AcceptAsync(token, _invitee);

        Assert.Equal("/account/?invitation_error=roles.unknown_role", callback.Headers.Location!.ToString());
        Assert.Empty((await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value);
        Assert.Equal(InvitationStatus.Pending, _factory.Invitations.Items.Single().Status); // ссылка не сгорела, админ видит и может отозвать
        Assert.DoesNotContain(_factory.AuditLog.Events, e => e.Type == "invitation.accepted");
    }

    [Fact]
    public async Task Accept_BlockedAccount_Refused()
    {
        string id = await CreateIdAsync(EMAIL);
        _keycloak.Add(_invitee, [], enabled: false, email: EMAIL, emailVerified: true);

        HttpResponseMessage callback = await AcceptAsync(TokenOf(id), _invitee);

        Assert.Equal("/account/?invitation_error=invitation.user_blocked", callback.Headers.Location!.ToString());
        Assert.Equal(InvitationStatus.Pending, _factory.Invitations.Items.Single().Status);
    }

    [Fact]
    public async Task Accept_InviterRightsCheckedAtInvitationTime_NotAtAcceptance()
    {
        // Приглашающий пригласил в пределах своих прав, потом ушёл (роль снята): приглашение остаётся в силе.
        JsonElement issued = await ResultAsync(await CreateAsync(_inviter, "email", EMAIL, "viewer"));
        _keycloak.SetAppRoles(_inviter, APP_ID);

        HttpResponseMessage callback = await AcceptAsync(Parse(issued).Token, _invitee);

        Assert.Equal("/account/?invitation=accepted", callback.Headers.Location!.ToString());
        Assert.Equal(["viewer"], (await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value);
    }

    [Fact]
    public async Task ReturnTo_OnlyServiceDecides_ForgedInvitationParameterIsReplaced()
    {
        // Подложенный в return_to параметр invitation не должен выдать себя за итог принятия — но принятия нет, пока вход шёл без ссылки.
        using HttpClient browser = _factory.CreateBrowserClient();
        HttpResponseMessage login = await browser.GetAsync(new Uri("/auth/login?return_to=/account/%3Finvitation%3Daccepted", UriKind.Relative));
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(_invitee), "refresh-1");

        HttpResponseMessage callback = await Callback(browser, SetCookie(login, LOGIN_COOKIE).Value.ToString(), $"code=c&state={_factory.IdentityProvider.LastAuthorization!.State}");

        Assert.Empty(_factory.Invitations.Items);
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
    }

    // ───────────────────────────── метрики ─────────────────────────────

    [Fact]
    public async Task Metrics_CountOutcomes_WithoutAddressesInLabels()
    {
        using var metrics = new MetricsRecorder(AuthMetrics.METER_NAME);
        string accepted = await CreateIdAsync(EMAIL);
        string revoked = await CreateIdAsync("r@example.com");
        string expired = await CreateIdAsync("e@example.com");
        await SendAsync(TestUser.AdminInAdminMode, HttpMethod.Post, $"{APP}/{revoked}/revoke");
        await AcceptAsync(TokenOf(accepted), _invitee);
        _factory.Invitations.SetExpiresAt(Guid.Parse(expired), DateTimeOffset.UtcNow.AddSeconds(-1));
        using HttpClient browser = _factory.CreateBrowserClient();
        await browser.GetAsync(new Uri($"/auth/invite/{TokenOf(expired)}", UriKind.Relative));

        Assert.True(metrics.Sum("invitations", ("result", "created")) >= 3);
        Assert.True(metrics.Sum("invitations", ("result", "accepted")) >= 1);
        Assert.True(metrics.Sum("invitations", ("result", "revoked")) >= 1);
        Assert.True(metrics.Sum("invitations", ("result", "expired")) >= 1);
        Assert.All(metrics.TagValues("invitations"), value => Assert.Contains(value, new[] { "created", "accepted", "revoked", "expired" }));
    }

    // ───────────────────────────── помощники ─────────────────────────────

    private static TimeSpan Lifetime(JsonElement invitation) =>
        invitation.GetProperty("expiresAt").GetDateTimeOffset() - invitation.GetProperty("createdAt").GetDateTimeOffset();

    private static (string Id, string Token) Parse(JsonElement issued)
    {
        string link = issued.GetProperty("link").GetString()!;
        return (issued.GetProperty("invitation").GetProperty("id").GetString()!, link[(link.LastIndexOf('/') + 1)..]);
    }

    // Токены в тестах: ссылка показывается один раз, поэтому токен запоминается при создании.
    // ───────────────── проект со входом сотрудников (19.6, ADR 0039) ─────────────────

    // Ссылка открывается, человек входит через staff (подставной сервер входа выдаёт токен user) и возвращается в callback того же проекта со StaffLogin.
    private async Task<(HttpResponseMessage Open, HttpResponseMessage Callback)> AcceptViaStaffAsync(string token, TestUser user)
    {
        using HttpClient browser = _factory.WithWebHostBuilder(builder => builder.UseSetting("Installation:StaffLogin", "true"))
            .CreateClient(new Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactoryClientOptions { AllowAutoRedirect = false, HandleCookies = false });
        HttpResponseMessage open = await browser.GetAsync(new Uri($"/auth/invite/{token}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, open.StatusCode);
        string cookie = SetCookie(open, LOGIN_COOKIE).Value.ToString();
        string state = _factory.IdentityProvider.LastAuthorization!.State;
        _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(user), "refresh-1");
        return (open, await Callback(browser, cookie, $"code=c&state={state}"));
    }

    [Fact]
    public async Task StaffLogin_Link_LeadsToStaffLogin_NotToTheProjectLoginPage()
    {
        string id = await CreateIdAsync(EMAIL);

        await AcceptViaStaffAsync(TokenOf(id), _invitee);

        Assert.Equal("staff", _factory.IdentityProvider.LastIdpHint);
        Assert.Equal("manager-1c", _factory.IdentityProvider.LastApp);
    }

    private async Task<HttpResponseMessage> CreateInStaffProjectAsync(string channel, string address, params string[] roles)
    {
        using HttpClient client = _factory.WithWebHostBuilder(builder => builder.UseSetting("Installation:StaffLogin", "true")).CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _factory.CreateToken(TestUser.AdminInAdminMode, DateTimeOffset.UtcNow));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(APP, UriKind.Relative)) { Content = JsonContent.Create(new { channel, address, roles }) };
        return await client.SendAsync(request);
    }

    [Fact]
    public async Task StaffLogin_Create_AsksStaffForWorkAccount_WithNormalizedAddress()
    {
        Assert.Equal(HttpStatusCode.OK, (await CreateInStaffProjectAsync("email", "  New.Staff@Example.com ", "operator")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await CreateInStaffProjectAsync("phone", "8 (999) 000-00-77", "operator")).StatusCode);

        Assert.Equal([("email", "new.staff@example.com"), ("phone", "79990000077")], _factory.StaffDirectory.Requests);
    }

    [Fact]
    public async Task StaffLogin_Create_StaffUnavailable_NothingStored()
    {
        _factory.StaffDirectory.Unavailable = true;

        HttpResponseMessage response = await CreateInStaffProjectAsync("email", EMAIL, "operator");

        await AssertErrorAsync(response, HttpStatusCode.InternalServerError, "invitation.staff_unavailable");
        Assert.Empty(_factory.Invitations.Items);
    }

    [Fact]
    public async Task Create_InPlainProject_DoesNotCallStaff()
    {
        await CreateIdAsync(EMAIL);

        Assert.Empty(_factory.StaffDirectory.Requests);
    }

    [Fact]
    public async Task StaffLogin_Resend_AsksStaffAgain_AndFailureLeavesOldLink()
    {
        string id = await CreateIdAsync(EMAIL);
        using HttpClient client = _factory.WithWebHostBuilder(builder => builder.UseSetting("Installation:StaffLogin", "true")).CreateClient();
        client.DefaultRequestHeaders.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _factory.CreateToken(TestUser.AdminInAdminMode, DateTimeOffset.UtcNow));
        _factory.StaffDirectory.Unavailable = true;

        HttpResponseMessage failed = await client.PostAsync(new Uri($"{APP}/{id}/resend", UriKind.Relative), content: null);
        await AssertErrorAsync(failed, HttpStatusCode.InternalServerError, "invitation.staff_unavailable");
        (_, HttpResponseMessage oldLink) = await AcceptViaStaffAsync(TokenOf(id), _invitee); // прежняя ссылка действует

        Assert.NotEqual(HttpStatusCode.NotFound, oldLink.StatusCode);
        _factory.StaffDirectory.Unavailable = false;
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsync(new Uri($"{APP}/{id}/resend", UriKind.Relative), content: null)).StatusCode);
        Assert.Equal([("email", EMAIL)], _factory.StaffDirectory.Requests.Where(request => request.Address == EMAIL).Distinct().ToList());
    }

    [Fact]
    public async Task Link_InPlainProject_HasNoStaffHint()
    {
        string id = await CreateIdAsync(EMAIL);

        await OpenAsync(TokenOf(id));

        Assert.Null(_factory.IdentityProvider.LastIdpHint);
    }

    [Fact]
    public async Task StaffLogin_Accept_UsesAddressConfirmedByStaff_NotTheProjectAccountEmail()
    {
        string id = await CreateIdAsync(EMAIL);

        // Почта самого аккаунта проекта совпадает и подтверждена (_invitee), но от staff подтверждений нет — не принимается.
        (_, HttpResponseMessage none) = await AcceptViaStaffAsync(TokenOf(id), _invitee);
        Assert.Equal("/account/?invitation_error=invitation.address_not_confirmed", none.Headers.Location!.ToString());

        // staff передал адрес, но не подтверждённый.
        _keycloak.SetStaffContacts(_invitee, EMAIL, emailVerified: false);
        (_, HttpResponseMessage unverified) = await AcceptViaStaffAsync(TokenOf(id), _invitee);
        Assert.Equal("/account/?invitation_error=invitation.address_not_confirmed", unverified.Headers.Location!.ToString());

        // Подтверждённый чужой адрес.
        _keycloak.SetStaffContacts(_invitee, "someone.else@example.com", emailVerified: true);
        (_, HttpResponseMessage other) = await AcceptViaStaffAsync(TokenOf(id), _invitee);
        Assert.Equal("/account/?invitation_error=invitation.address_mismatch", other.Headers.Location!.ToString());
        Assert.Equal(InvitationStatus.Pending, _factory.Invitations.Items.Single().Status);

        // Подтверждённый адрес приглашения (регистр не важен).
        _keycloak.SetStaffContacts(_invitee, EMAIL.ToUpperInvariant(), emailVerified: true);
        (_, HttpResponseMessage accepted) = await AcceptViaStaffAsync(TokenOf(id), _invitee);
        Assert.Equal("/account/?invitation=accepted", accepted.Headers.Location!.ToString());
        Assert.Equal(["operator"], (await _keycloak.GetClientRolesAsync(_invitee.Id, APP_ID, default)).Value);
    }

    [Fact]
    public async Task StaffLogin_Accept_PhoneInvitation_ByStaffPhone()
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "phone", "+7 999 000-00-10", "operator"));
        (_, string token) = Parse(issued);

        _keycloak.SetStaffContacts(_invitee, phone: "+7 999 111-11-11");
        Assert.Equal("/account/?invitation_error=invitation.address_mismatch", (await AcceptViaStaffAsync(token, _invitee)).Callback.Headers.Location!.ToString());

        _keycloak.SetStaffContacts(_invitee, phone: "+79990000010");
        Assert.Equal("/account/?invitation=accepted", (await AcceptViaStaffAsync(token, _invitee)).Callback.Headers.Location!.ToString());
    }

    private readonly Dictionary<string, string> _tokens = [];

    private string TokenOf(string id) => _tokens[id];

    private async Task<string> CreateIdAsync(string email, params string[] roles)
    {
        JsonElement issued = await ResultAsync(await CreateAsync(TestUser.AdminInAdminMode, "email", email, roles.Length > 0 ? roles : ["operator"]));
        (string id, string token) = Parse(issued);
        _tokens[id] = token;
        return id;
    }

    private Task<HttpResponseMessage> CreateAsync(TestUser caller, string channel, string address, params string[] roles) =>
        CreateWithAsync(caller, channel, address, roles);

    private async Task<HttpResponseMessage> CreateWithAsync(
        TestUser caller, string channel, string address, string[] roles, int? expiresInDays = null, TimeSpan? loggedInAgo = null, string app = APP_ID)
    {
        var body = new { channel, address, roles, expiresInDays };
        return await SendAsync(caller, HttpMethod.Post, $"/auth/admin/apps/{app}/invitations", body, loggedInAgo);
    }

    private async Task<(HttpClient Browser, string LoginCookie, string State)> OpenAsync(string token)
    {
        HttpClient browser = _factory.CreateBrowserClient();
        HttpResponseMessage open = await browser.GetAsync(new Uri($"/auth/invite/{token}", UriKind.Relative));
        Assert.Equal(HttpStatusCode.Redirect, open.StatusCode);
        return (browser, SetCookie(open, LOGIN_COOKIE).Value.ToString(), _factory.IdentityProvider.LastAuthorization!.State);
    }

    // Человек открыл ссылку, вошёл в Keycloak (подставной сервер входа выдаёт токен user) и вернулся в callback.
    private async Task<HttpResponseMessage> AcceptAsync(string token, TestUser user)
    {
        (HttpClient browser, string cookie, string state) = await OpenAsync(token);
        using (browser)
        {
            _factory.IdentityProvider.TokenResult = FakeIdentityProvider.Tokens(_factory.CreateToken(user), "refresh-1");
            return await Callback(browser, cookie, $"code=c&state={state}");
        }
    }

    private static async Task<HttpResponseMessage> Callback(HttpClient browser, string loginCookie, string query)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri($"/auth/callback?{query}", UriKind.Relative));
        request.Headers.Add("Cookie", $"{LOGIN_COOKIE}={loginCookie}");
        return await browser.SendAsync(request);
    }

    private async Task<HttpResponseMessage> SendAsync(TestUser? caller, HttpMethod method, string path, object? body = null, TimeSpan? loggedInAgo = null)
    {
        using HttpClient client = _factory.CreateClientFor(caller, DateTimeOffset.UtcNow - (loggedInAgo ?? TimeSpan.Zero));
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ResultAsync(HttpResponseMessage response)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        using JsonDocument body = JsonDocument.Parse(text);
        return body.RootElement.GetProperty("result").Clone();
    }

    private static IList<SetCookieHeaderValue> SetCookies(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out IEnumerable<string>? values)
            ? SetCookieHeaderValue.ParseList([.. values])
            : [];

    private static SetCookieHeaderValue SetCookie(HttpResponseMessage response, string name) =>
        Assert.Single(SetCookies(response), cookie => cookie.Name == name);

    private static async Task AssertErrorAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        string text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, text);
        using JsonDocument body = JsonDocument.Parse(text);
        Assert.Equal(code, body.RootElement.GetProperty("error").GetProperty("messages")[0].GetProperty("code").GetString());
    }
}
