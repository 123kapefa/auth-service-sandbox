using System.Security.Cryptography;
using System.Text;

namespace AuthService.Domain.Invitations;

/// <summary>Куда отправлено приглашение: адрес — почта или номер телефона.</summary>
public enum InvitationChannel
{
    Email,
    Phone,
}

/// <summary>Состояние приглашения. Просроченное в базе остаётся «ожидает» до первого обращения; для людей срок смотрится по ExpiresAt.</summary>
public enum InvitationStatus
{
    Pending,
    Accepted,
    Revoked,
    Expired,
}

/// <summary>
/// Приглашение сотрудника (14.7): человеку по почте или номеру выдаётся ссылка, после входа по ней ему автоматически выдаются роли
/// приложения. Токен ссылки — случайный и длинный, в базе лежит только его хеш SHA-256 (дамп базы не раскрывает ссылки).
/// Переходы состояния (принять, отозвать, просрочить, обновить ссылку) делает хранилище одним атомарным обновлением: два одновременных
/// принятия не выдадут роль дважды, а отозванная ссылка не сработает ни в какой гонке.
/// </summary>
public sealed class Invitation
{
    public const int MAX_CLIENT_ID_LENGTH = 255;
    public const int MAX_ROLE_LENGTH = 255;
    public const int MAX_ADDRESS_LENGTH = 255;
    public const int MAX_ROLES = 20;
    public const int MAX_NAME_LENGTH = 255;
    public const int TOKEN_HASH_LENGTH = 64;

    /// <summary>Сколько живёт приглашение, если срок не указан.</summary>
    public static readonly TimeSpan DefaultLifetime = TimeSpan.FromDays(7);

    /// <summary>Самый долгий срок: приглашение — не вечный пропуск.</summary>
    public static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(30);

    private Invitation()
    {
    }

    public Guid Id { get; private set; }

    /// <summary>Приложение (clientId), роли которого выдаются.</summary>
    public string ClientId { get; private set; } = string.Empty;

    /// <summary>Выдаваемые роли приложения (не пусто).</summary>
    public IReadOnlyList<string> Roles { get; private set; } = [];

    public InvitationChannel Channel { get; private set; }

    /// <summary>Приведённый адрес: почта в нижнем регистре или номер из одних цифр.</summary>
    public string Address { get; private set; } = string.Empty;

    /// <summary>SHA-256 токена ссылки в шестнадцатеричной записи (64 символа): самого токена в базе нет.</summary>
    public string TokenHash { get; private set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>Кто пригласил (sub); null — приглашение создал сервис без человека.</summary>
    public Guid? InvitedBy { get; private set; }

    /// <summary>Как звали пригласившего (для списка; он мог потом уйти).</summary>
    public string? InvitedByName { get; private set; }

    public InvitationStatus Status { get; private set; }

    public DateTimeOffset? AcceptedAt { get; private set; }

    /// <summary>Кто принял (sub).</summary>
    public Guid? AcceptedBy { get; private set; }

    public DateTimeOffset? RevokedAt { get; private set; }

    public static Invitation Create(
        DateTimeOffset now,
        string clientId,
        IReadOnlyList<string> roles,
        InvitationChannel channel,
        string address,
        string tokenHash,
        TimeSpan lifetime,
        Guid? invitedBy,
        string? invitedByName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(clientId);
        ArgumentNullException.ThrowIfNull(roles);
        ArgumentException.ThrowIfNullOrWhiteSpace(address);
        ArgumentNullException.ThrowIfNull(tokenHash);
        if (roles.Count == 0)
        {
            throw new ArgumentException("Roles are required.", nameof(roles));
        }

        return new Invitation
        {
            Id = Guid.CreateVersion7(now),
            ClientId = clientId,
            Roles = roles,
            Channel = channel,
            Address = address,
            TokenHash = tokenHash,
            CreatedAt = now,
            ExpiresAt = now + lifetime,
            InvitedBy = invitedBy,
            InvitedByName = invitedByName,
            Status = InvitationStatus.Pending,
        };
    }

    /// <summary>Состояние на момент now: ожидающее приглашение с истёкшим сроком — просроченное.</summary>
    public InvitationStatus StatusAt(DateTimeOffset now) =>
        Status == InvitationStatus.Pending && ExpiresAt <= now ? InvitationStatus.Expired : Status;

    /// <summary>Новый случайный токен: 32 байта (256 бит) в base64url, без «=» — безопасен в адресе.</summary>
    public static string NewToken() => Base64Url(RandomNumberGenerator.GetBytes(32));

    public static string Hash(string token)
    {
        ArgumentNullException.ThrowIfNull(token);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(token)));
    }

    /// <summary>Номер — только цифры, российский «8…» — как «7…»; почта — в нижнем регистре без пробелов.</summary>
    public static string NormalizeAddress(InvitationChannel channel, string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (channel == InvitationChannel.Email)
        {
            return address.Trim().ToLowerInvariant();
        }

        string digits = new([.. address.Where(char.IsAsciiDigit)]);
        return digits.Length == 11 && digits[0] == '8' ? "7" + digits[1..] : digits;
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
