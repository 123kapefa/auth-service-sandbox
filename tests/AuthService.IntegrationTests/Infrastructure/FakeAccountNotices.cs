using System.Collections.ObjectModel;
using AuthService.Core.Abstractions;
using CSharpFunctionalExtensions;
using SharedKernel;

namespace AuthService.IntegrationTests.Infrastructure;

/// <summary>Уведомления в память вместо плагина Keycloak platform-account-notice. Failure — что вернёт отправка.</summary>
public sealed class FakeAccountNotices : IAccountNotices
{
    /// <summary>Отправленные уведомления: (кому, что).</summary>
    public Collection<(Guid UserId, SignInMethodNotice Notice)> Sent { get; } = [];

    /// <summary>Уведомления о смене номера поддержкой: (кому, номер в скрытом виде).</summary>
    public Collection<(Guid UserId, string MaskedPhone)> PhoneChanges { get; } = [];

    /// <summary>Что вернёт отправка письма о смене номера вместо «email» (например, none — у человека нет почты).</summary>
    public string PhoneChangeOutcome { get; set; } = "email";

    /// <summary>Уведомления о входе с нового устройства: (кому, что).</summary>
    public Collection<(Guid UserId, NewDeviceNotice Notice)> NewDevices { get; } = [];

    /// <summary>Что вернёт отправка уведомления о новом устройстве вместо «email» (sms, none, budget).</summary>
    public string NewDeviceOutcome { get; set; } = "email";

    /// <summary>Пауза перед ответом на уведомление о новом устройстве (проверка, что вход не ждёт письма).</summary>
    public TimeSpan NewDeviceDelay { get; set; }

    /// <summary>Кому сообщили, что уведомления о новых устройствах выключены.</summary>
    public Collection<Guid> NoticesOff { get; } = [];

    public Error? Failure { get; set; }

    public void Reset()
    {
        Sent.Clear();
        PhoneChanges.Clear();
        PhoneChangeOutcome = "email";
        NewDevices.Clear();
        NoticesOff.Clear();
        NewDeviceOutcome = "email";
        NewDeviceDelay = TimeSpan.Zero;
        Failure = null;
    }

    public Task<Result<string, Error>> SignInMethodsChangedAsync(Guid userId, SignInMethodNotice notice, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<string, Error>(Failure));
        }

        Sent.Add((userId, notice));
        return Task.FromResult(Result.Success<string, Error>("email"));
    }

    public Task<Result<string, Error>> PhoneChangedAsync(Guid userId, string maskedPhone, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<string, Error>(Failure));
        }

        PhoneChanges.Add((userId, maskedPhone));
        return Task.FromResult(Result.Success<string, Error>(PhoneChangeOutcome));
    }

    public async Task<Result<string, Error>> NewDeviceAsync(Guid userId, NewDeviceNotice notice, CancellationToken cancellationToken)
    {
        if (NewDeviceDelay > TimeSpan.Zero)
        {
            await Task.Delay(NewDeviceDelay, cancellationToken);
        }

        if (Failure is not null)
        {
            return Result.Failure<string, Error>(Failure);
        }

        NewDevices.Add((userId, notice));
        return Result.Success<string, Error>(NewDeviceOutcome);
    }

    public Task<Result<string, Error>> NewDeviceNoticesOffAsync(Guid userId, CancellationToken cancellationToken)
    {
        if (Failure is not null)
        {
            return Task.FromResult(Result.Failure<string, Error>(Failure));
        }

        NoticesOff.Add(userId);
        return Task.FromResult(Result.Success<string, Error>(NewDeviceOutcome));
    }
}
