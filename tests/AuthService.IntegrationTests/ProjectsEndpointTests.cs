using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using AuthService.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Xunit;

namespace AuthService.IntegrationTests;

/// <summary>19.3–19.4: GET /auth/projects — список проектов установки у входа сотрудников и у проекта со входом сотрудников; в обычном проекте — 404; без входа — 401.</summary>
public sealed class ProjectsEndpointTests(AuthServiceWebFactory factory) : IClassFixture<AuthServiceWebFactory>
{
    private HttpClient ClientFor(Action<IWebHostBuilder> configure, bool signedIn = true)
    {
        HttpClient client = factory.WithWebHostBuilder(configure).CreateClient();
        if (signedIn)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", factory.CreateToken(TestUser.Customer));
        }

        return client;
    }

    private static void Projects(IWebHostBuilder builder)
    {
        builder.UseSetting("Installation:Projects:0:Code", "shop");
        builder.UseSetting("Installation:Projects:0:Name", "Магазин");
        builder.UseSetting("Installation:Projects:0:Url", "https://shop.company.com");
    }

    [Theory]
    [InlineData("Staff", false)]
    [InlineData("Project", true)]
    public async Task ReturnsProjectList_OnStaffInstance_AndOnProjectWithStaffLogin(string role, bool staffLogin)
    {
        using HttpClient client = ClientFor(builder =>
        {
            builder.UseSetting("Installation:Role", role);
            builder.UseSetting("Installation:StaffLogin", staffLogin ? "true" : "false");
            Projects(builder);
        });

        HttpResponseMessage response = await client.GetAsync(new Uri("/auth/projects", UriKind.Relative));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        JsonElement project = Assert.Single(body.RootElement.GetProperty("result").GetProperty("projects").EnumerateArray());
        Assert.Equal(("shop", "Магазин", "https://shop.company.com"), (project.GetProperty("code").GetString(), project.GetProperty("name").GetString(), project.GetProperty("url").GetString()));
    }

    [Fact]
    public async Task PlainProject_Answers404()
    {
        using HttpClient client = ClientFor(_ => { });

        HttpResponseMessage response = await client.GetAsync(new Uri("/auth/projects", UriKind.Relative));

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task WithoutSignIn_401()
    {
        using HttpClient client = ClientFor(builder => builder.UseSetting("Installation:Role", "Staff"), signedIn: false);

        HttpResponseMessage response = await client.GetAsync(new Uri("/auth/projects", UriKind.Relative));

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }
}
