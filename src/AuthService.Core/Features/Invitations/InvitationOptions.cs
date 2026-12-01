using AuthService.Domain.Invitations;

namespace AuthService.Core.Features.Invitations;

/// <summary>Секция Invitations: срок действия ссылки по умолчанию (дни).</summary>
public sealed class InvitationOptions
{
    public const string SECTION_NAME = "Invitations";

    /// <summary>Сколько дней действует ссылка, если админ не указал срок (по умолчанию 7).</summary>
    public int DefaultDays { get; set; } = (int)Invitation.DefaultLifetime.TotalDays;

    /// <summary>Самый долгий срок, который можно указать при создании.</summary>
    public int MaxDays { get; set; } = (int)Invitation.MaxLifetime.TotalDays;
}
