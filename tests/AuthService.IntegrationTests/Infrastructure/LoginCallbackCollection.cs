using Xunit;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>
/// Тесты, которые доводят вход до /auth/callback и считают его исходы: счётчик входов общий на процесс, поэтому они идут по очереди — иначе вход
/// из одного теста попадёт в проверку «успешных входов не было» другого.
/// </summary>
[CollectionDefinition(NAME)]
public sealed class LoginCallbackCollection : ICollectionFixture<AuthServiceWebFactory>
{
    public const string NAME = "login-callback";
}
