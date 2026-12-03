using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using AuthService.Contracts.Services;
using AuthService.Core.Abstractions;
using AuthService.Core.Authorization;
using AuthService.Domain.AuditLog;
using AuthService.IntegrationTests.Infrastructure;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>
/// Подтверждение действий (step-up, 17.5): приложение объявляет минимум в каталоге, админ проекта может только усилить —
/// итог максимум из двух; ниже объявленного нельзя, изменение — в журнале аудита.
/// </summary>
public sealed class StepUpPermissionsTests : IClassFixture<AuthServiceWebFactory>
{
    private const string ORDERS = "orders";
    private const string PERMISSIONS = "/auth/admin/apps/orders/permissions";
    private static readonly Guid _key = Guid.NewGuid();

    private readonly AuthServiceWebFactory _factory;
    private readonly FakeIdentityAdmin _keycloak;

    public StepUpPermissionsTests(AuthServiceWebFactory factory)
    {
        _factory = factory;
        _keycloak = factory.IdentityAdmin;
        _keycloak.Reset();
        _keycloak.SeedAppRoles();
        _keycloak.AddApp(ORDERS, defaultRole: "customer");
        _factory.AuditLog.Reset();
    }

    [Fact]
    public async Task Declare_StepUpStoredAsCodeLevel_ListedAsEffectiveAndDeclared()
    {
        await DeclareAsync(new DeclareCatalogRequest(
            [new("orders.view", "Свои заказы"), new("orders.cancel", "Отмена заказа", StepUpLevels.RECENT)], []));

        Assert.Null(Single("orders.view").StepUp);
        Assert.Equal(StepUpLevels.RECENT, Single("orders.cancel").StepUp);
        JsonElement cancel = Permission(await ListAsync(), "orders.cancel");
        Assert.Equal(StepUpLevels.RECENT, cancel.GetProperty("stepUp").GetString());
        Assert.Equal(StepUpLevels.RECENT, cancel.GetProperty("stepUpDeclared").GetString());
        Assert.Equal(StepUpLevels.NONE, Permission(await ListAsync(), "orders.view").GetProperty("stepUp").GetString());
    }

    [Fact]
    public async Task Declare_UnknownLevel_Rejected()
    {
        HttpResponseMessage response = await DeclareRawAsync(new DeclareCatalogRequest([new("orders.cancel", null, "paranoid")], []));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.DoesNotContain(_keycloak.AppRolesOf(ORDERS), role => role.Name == "orders.cancel");
    }

    [Fact]
    public async Task Admin_RaisesAboveDeclared_EffectiveIsMax_Audited()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", "Отмена заказа", StepUpLevels.RECENT)], []));
        _factory.AuditLog.Reset();

        JsonElement list = await ResultAsync(await SetAsync("orders.cancel", StepUpLevels.SECOND_FACTOR));

        JsonElement cancel = Permission(list, "orders.cancel");
        Assert.Equal(StepUpLevels.SECOND_FACTOR, cancel.GetProperty("stepUp").GetString());
        Assert.Equal(StepUpLevels.RECENT, cancel.GetProperty("stepUpDeclared").GetString());
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal((AuditActions.PERMISSION_STEP_UP_CHANGED, AuditActions.PERMISSION_OBJECT, "orders.cancel"), (entry.Action, entry.ObjectType, entry.ObjectName));
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        Assert.Equal(StepUpLevels.RECENT, changes.RootElement.GetProperty("stepUp").GetProperty("old").GetString());
        Assert.Equal(StepUpLevels.SECOND_FACTOR, changes.RootElement.GetProperty("stepUp").GetProperty("new").GetString());
        Assert.Equal("orders", changes.RootElement.GetProperty("app").GetString());
    }

    [Fact]
    public async Task Admin_CannotLowerBelowDeclared()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.SECOND_FACTOR)], []));
        _factory.AuditLog.Reset();

        await AssertErrorAsync(await SetAsync("orders.cancel", StepUpLevels.RECENT), HttpStatusCode.Conflict, "apps.step_up_below_declared");

        Assert.Equal(StepUpLevels.SECOND_FACTOR, Single("orders.cancel").EffectiveStepUp);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Admin_None_RemovesOnlyOwnRaise_DeclaredStays()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.RECENT)], []));
        await ResultAsync(await SetAsync("orders.cancel", StepUpLevels.SECOND_FACTOR));

        JsonElement cancel = Permission(await ResultAsync(await SetAsync("orders.cancel", StepUpLevels.NONE)), "orders.cancel");

        Assert.Null(Single("orders.cancel").StepUpAdmin);
        Assert.Equal(StepUpLevels.RECENT, cancel.GetProperty("stepUp").GetString());
        Assert.Equal(StepUpLevels.RECENT, cancel.GetProperty("stepUpDeclared").GetString());
        Assert.Equal(StepUpLevels.NONE, cancel.GetProperty("stepUpAdmin").GetString());
    }

    [Fact]
    public async Task Admin_FixesLevelEqualToDeclared_StaysWhenAppDropsItsOwn()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.RECENT)], []));

        // Равно объявленному — не «снять», а зафиксировать за админом.
        JsonElement fixedLevel = Permission(await ResultAsync(await SetAsync("orders.cancel", StepUpLevels.RECENT)), "orders.cancel");
        Assert.Equal(StepUpLevels.RECENT, Single("orders.cancel").StepUpAdmin);
        Assert.Equal(StepUpLevels.RECENT, fixedLevel.GetProperty("stepUpAdmin").GetString());

        // Следующий старт: приложение больше не требует подтверждения — усиление админа остаётся, итог — максимум.
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null)], []));
        Assert.Null(Single("orders.cancel").StepUp);
        Assert.Equal(StepUpLevels.RECENT, Single("orders.cancel").StepUpAdmin);
        Assert.Equal(StepUpLevels.RECENT, Single("orders.cancel").EffectiveStepUp);
    }

    [Fact]
    public async Task Declare_LoweringByServiceKey_KeepsAdminRaise_AndIsAudited()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.SECOND_FACTOR)], []));
        await ResultAsync(await SetAsync("orders.cancel", StepUpLevels.SECOND_FACTOR));
        _factory.AuditLog.Reset();

        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.RECENT)], []));

        Assert.Equal(StepUpLevels.SECOND_FACTOR, Single("orders.cancel").EffectiveStepUp);
        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries);
        Assert.Equal(AuditActions.PERMISSION_STEP_UP_CHANGED, entry.Action);
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        Assert.Equal(StepUpLevels.SECOND_FACTOR, changes.RootElement.GetProperty("stepUp").GetProperty("old").GetString());
        Assert.Equal(StepUpLevels.SECOND_FACTOR, changes.RootElement.GetProperty("stepUp").GetProperty("new").GetString());
        Assert.Equal(AppRoleKinds.SOURCE_CODE, changes.RootElement.GetProperty("source").GetString());
    }

    [Fact]
    public async Task Declare_NewPermissionWithStepUp_IsAudited()
    {
        _factory.AuditLog.Reset();

        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.RECENT), new("orders.view", null)], []));

        Assert.Equal(
            [AuditActions.PERMISSION_CREATED, AuditActions.PERMISSION_STEP_UP_CHANGED, AuditActions.PERMISSION_CREATED],
            _factory.AuditLog.Entries.Select(entry => entry.Action));
        AuditEntry entry = _factory.AuditLog.Entries.Single(entry => entry.Action == AuditActions.PERMISSION_STEP_UP_CHANGED);
        Assert.Equal("orders.cancel", entry.ObjectName);
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        Assert.Equal(StepUpLevels.NONE, changes.RootElement.GetProperty("stepUp").GetProperty("old").GetString());
        Assert.Equal(StepUpLevels.RECENT, changes.RootElement.GetProperty("stepUp").GetProperty("new").GetString());
    }

    [Fact]
    public async Task Declare_ChangedCodeLevel_IsAuditedOldToNew()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.RECENT)], []));
        _factory.AuditLog.Reset();

        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.SECOND_FACTOR)], []));

        AuditEntry entry = Assert.Single(_factory.AuditLog.Entries, entry => entry.Action == AuditActions.PERMISSION_STEP_UP_CHANGED);
        using JsonDocument changes = JsonDocument.Parse(entry.Changes);
        Assert.Equal(StepUpLevels.RECENT, changes.RootElement.GetProperty("stepUp").GetProperty("old").GetString());
        Assert.Equal(StepUpLevels.SECOND_FACTOR, changes.RootElement.GetProperty("stepUp").GetProperty("new").GetString());
    }

    [Fact]
    public async Task Admin_OldLogin_ReauthenticationRequired_NothingSaved()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.view", null)], []));
        _factory.AuditLog.Reset();
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode, DateTimeOffset.UtcNow.AddMinutes(-10));

        HttpResponseMessage response = await client.PutAsJsonAsync(
            new Uri($"{PERMISSIONS}/orders.view/step-up", UriKind.Relative), new { level = StepUpLevels.RECENT });

        await AssertErrorAsync(response, HttpStatusCode.Forbidden, "auth.reauthentication_required");
        Assert.Null(Single("orders.view").StepUpAdmin);
        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Admin_TokenReissueFails_StillSavedAndAudited_ResponseOk()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null)], [new("manager", "Сотрудник", ["orders.cancel"])]));
        _factory.AuditLog.Reset();
        _keycloak.RoleVersionBumpFails = true;

        JsonElement list = await ResultAsync(await SetAsync("orders.cancel", StepUpLevels.RECENT));

        // Переиздание токенов — по возможности: уровень сохранён и записан в журнал, ответ не сломан.
        Assert.Equal(StepUpLevels.RECENT, Single("orders.cancel").StepUpAdmin);
        Assert.Equal(StepUpLevels.RECENT, Permission(list, "orders.cancel").GetProperty("stepUp").GetString());
        Assert.Equal(AuditActions.PERMISSION_STEP_UP_CHANGED, Assert.Single(_factory.AuditLog.Entries).Action);
    }

    [Fact]
    public async Task Admin_RaisesPermissionWithoutLevel_AndRemovesItAgain()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.view", null)], []));
        _factory.AuditLog.Reset();

        await ResultAsync(await SetAsync("orders.view", StepUpLevels.RECENT));
        Assert.Equal(StepUpLevels.RECENT, Single("orders.view").EffectiveStepUp);
        Assert.Null(Single("orders.view").StepUp);

        JsonElement list = await ResultAsync(await SetAsync("orders.view", StepUpLevels.NONE));
        Assert.Equal(StepUpLevels.NONE, Permission(list, "orders.view").GetProperty("stepUp").GetString());
        Assert.Null(Single("orders.view").StepUpAdmin);
        Assert.Equal(
            [AuditActions.PERMISSION_STEP_UP_CHANGED, AuditActions.PERMISSION_STEP_UP_CHANGED],
            _factory.AuditLog.Entries.Select(entry => entry.Action));
    }

    [Fact]
    public async Task Admin_SameLevelAgain_NoNewAuditEntry()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.view", null)], []));
        await ResultAsync(await SetAsync("orders.view", StepUpLevels.RECENT));
        _factory.AuditLog.Reset();

        await ResultAsync(await SetAsync("orders.view", StepUpLevels.RECENT));

        Assert.Empty(_factory.AuditLog.Entries);
    }

    [Fact]
    public async Task Declare_Again_KeepsAdminRaise_AndUpdatesCodeLevel()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.RECENT)], []));
        await ResultAsync(await SetAsync("orders.cancel", StepUpLevels.SECOND_FACTOR));

        // Следующий старт сервиса: код объявляет то же — усиление админа не затирается.
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null, StepUpLevels.RECENT)], []));
        Assert.Equal(StepUpLevels.SECOND_FACTOR, Single("orders.cancel").EffectiveStepUp);

        // Код убрал требование — остаётся усиление админа.
        await DeclareAsync(new DeclareCatalogRequest([new("orders.cancel", null)], []));
        Assert.Null(Single("orders.cancel").StepUp);
        Assert.Equal(StepUpLevels.SECOND_FACTOR, Single("orders.cancel").EffectiveStepUp);
    }

    [Fact]
    public async Task Admin_RaiseRefreshesTokensOfRolesWithThePermission()
    {
        await DeclareAsync(new DeclareCatalogRequest(
            [new("orders.cancel", null)], [new("manager", "Сотрудник", ["orders.cancel"]), new("customer", "Покупатель", [])]));
        long? before = _keycloak.AppRolesOf(ORDERS).Single(role => role.Name == "manager").Version;

        await ResultAsync(await SetAsync("orders.cancel", StepUpLevels.RECENT));

        Assert.NotEqual(before, _keycloak.AppRolesOf(ORDERS).Single(role => role.Name == "manager").Version);
    }

    [Theory]
    [InlineData("paranoid", "value.is.invalid")]
    [InlineData("", "value.is.required")]
    public async Task Set_BadLevel_BadRequest(string level, string code)
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.view", null)], []));

        await AssertErrorAsync(await SetAsync("orders.view", level), HttpStatusCode.BadRequest, code);
    }

    [Fact]
    public async Task Set_UnknownPermission_NotFound_Role_BadRequest()
    {
        await DeclareAsync(new DeclareCatalogRequest([new("orders.view", null)], [new("customer", null, ["orders.view"])]));

        Assert.Equal(HttpStatusCode.NotFound, (await SetAsync("orders.nothing", StepUpLevels.RECENT)).StatusCode);
        await AssertErrorAsync(await SetAsync("customer", StepUpLevels.RECENT), HttpStatusCode.BadRequest, "permissions.not_permission");
    }

    [Fact]
    public async Task Set_ManagerWithoutRolesManage_Forbidden()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.ManagerInManagerMode);

        HttpResponseMessage response = await client.PutAsJsonAsync(
            new Uri($"{PERMISSIONS}/orders.view/step-up", UriKind.Relative), new { level = StepUpLevels.RECENT });

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    private AppRole Single(string name) => _keycloak.AppRolesOf(ORDERS).Single(role => role.Name == name);

    private async Task DeclareAsync(DeclareCatalogRequest catalog) =>
        Assert.Equal(HttpStatusCode.OK, (await DeclareRawAsync(catalog)).StatusCode);

    private async Task<HttpResponseMessage> DeclareRawAsync(DeclareCatalogRequest catalog)
    {
        using HttpClient client = _factory.CreateClientWithToken(
            _factory.CreateServiceToken($"service-{ORDERS}", _key, AuthServicePermissions.ServiceAccess.CATALOG_DECLARE));
        return await client.PutAsJsonAsync(new Uri("/auth/services/catalog", UriKind.Relative), catalog);
    }

    private async Task<JsonElement> ListAsync()
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        return await ResultAsync(await client.GetAsync(new Uri(PERMISSIONS, UriKind.Relative)));
    }

    private async Task<HttpResponseMessage> SetAsync(string permission, string level)
    {
        using HttpClient client = _factory.CreateClientFor(TestUser.AdminInAdminMode);
        return await client.PutAsJsonAsync(new Uri($"{PERMISSIONS}/{permission}/step-up", UriKind.Relative), new { level });
    }

    private static JsonElement Permission(JsonElement list, string name) =>
        list.EnumerateArray().Single(permission => permission.GetProperty("name").GetString() == name);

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
