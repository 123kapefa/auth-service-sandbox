using System.Collections.ObjectModel;
using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Приложения проекта в памяти вместо плагина Keycloak platform-apps. Failure — что вернёт любой вызов.</summary>
public sealed class FakeProjectApps : IProjectApps
{
    public Collection<ProjectApp> Apps { get; } = [];

    public Error? Failure { get; set; }

    public int Writes { get; private set; }

    public void Reset()
    {
        Apps.Clear();
        Failure = null;
        Writes = 0;
    }

    public Task<Result<IReadOnlyList<ProjectApp>, Error>> ListAsync(CancellationToken cancellationToken) =>
        Task.FromResult(Failure is not null
            ? Result.Failure<IReadOnlyList<ProjectApp>, Error>(Failure)
            : Result.Success<IReadOnlyList<ProjectApp>, Error>([.. Apps]));

    public Task<Result<ProjectApp, Error>> CreateAsync(NewProjectApp app, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<ProjectApp, Error>(Failure));
        }

        if (Apps.Any(existing => existing.Code == app.Code))
        {
            return Task.FromResult(Result.Failure<ProjectApp, Error>(ProjectAppsErrors.Exists()));
        }

        var created = new ProjectApp(app.Code, app.Name, app.WebUrls, app.DefaultRole);
        Apps.Add(created);
        Writes++;
        return Task.FromResult(Result.Success<ProjectApp, Error>(created));
    }

    public Task<Result<ProjectApp, Error>> SetWebUrlsAsync(string code, IReadOnlyList<string> webUrls, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<ProjectApp, Error>(Failure));
        }

        ProjectApp? current = Apps.FirstOrDefault(existing => existing.Code == code);
        if (current is null)
        {
            return Task.FromResult(Result.Failure<ProjectApp, Error>(IdentityProviderErrors.AppNotFound()));
        }

        ProjectApp updated = current with { WebUrls = webUrls };
        Apps[Apps.IndexOf(current)] = updated;
        Writes++;
        return Task.FromResult(Result.Success<ProjectApp, Error>(updated));
    }
}
