using SharedKernel;

namespace AuthService.Core.Features.FirstSetup;

public static class FirstSetupErrors
{
    /// <summary>Настройка закрыта (админ уже есть, код не выпускался, настройка выключена): снаружи — 404, причина не раскрывается.</summary>
    public static Error Closed() =>
        Error.NotFound("first_setup.closed", "Страница не найдена.");

    /// <summary>
    /// Код не подошёл: неверный, просроченный или исчерпан лимит попыток — для человека это одно и то же (403), какое именно из трёх,
    /// не раскрывается: перебирающему незачем знать, что лимит кончился.
    /// </summary>
    public static Error CodeRejected() =>
        Error.Authorization("first_setup.code_rejected", "Код не подошёл. Возьмите свежий код из журнала сервиса.");

    /// <summary>Эту почту или номер уже занял другой аккаунт.</summary>
    public static Error ContactTaken() =>
        Error.Conflict("first_setup.contact_taken", "Эта почта или номер уже заняты другим аккаунтом.");

    /// <summary>Пароль не прошёл политику проекта (длина, пароль из базы утечек и т. п.).</summary>
    public static Error PasswordRejected() =>
        Error.Validation("first_setup.password_rejected", "Пароль не подходит: он слишком простой или найден в базах утечек. Придумайте другой.");

    /// <summary>Не удалось включить требование второго фактора: без него первый админ вошёл бы одним паролем, поэтому админ не создаётся.</summary>
    public static Error SecondFactorNotEnabled(string reason) =>
        Error.Failure("first_setup.second_factor_not_enabled", $"Не удалось включить второй фактор для админов, админ не создан: {reason}");
}
