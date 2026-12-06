using System.Security.Cryptography;
using System.Text;

namespace AuthService.Domain.FirstSetup;

/// <summary>
/// Состояние первичной настройки (16.1.1, ADR 0035): одна строка на сервис. Пока в проекте нет админа, сервис выпускает одноразовый код, печатает
/// его в журнал и хранит только хеш SHA-256 (дамп базы кода не раскрывает). Каждый выпуск заменяет строку целиком: прежний код перестаёт работать,
/// счётчик попыток обнуляется, закрытие снимается. Попытки считаются на строку, а не на адрес: лимит на сервис (адрес ограничивает слой запросов).
/// </summary>
public sealed class FirstSetupState
{
    /// <summary>Строка одна: идентификатор всегда 1.</summary>
    public const int ROW_ID = 1;

    public const int HASH_LENGTH = 64;

    /// <summary>Сколько случайных байт в коде: 16 = 128 бит.</summary>
    public const int CODE_BYTES = 16;

    private FirstSetupState()
    {
    }

    public int Id { get; private set; } = ROW_ID;

    /// <summary>SHA-256 кода (hex, строчные).</summary>
    public string CodeHash { get; private set; } = string.Empty;

    public DateTimeOffset IssuedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    /// <summary>Сколько проверок кода уже было с этого выпуска, верных тоже: лимит держит перебор.</summary>
    public int Attempts { get; private set; }

    /// <summary>Когда настройка закрыта (админ создан или в проекте уже есть админ); null — открыта.</summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    public static FirstSetupState Issue(string codeHash, DateTimeOffset now, TimeSpan lifetime)
    {
        ArgumentException.ThrowIfNullOrEmpty(codeHash);
        return new FirstSetupState { CodeHash = codeHash, IssuedAt = now, ExpiresAt = now + lifetime };
    }

    /// <summary>Новый случайный код: 128 бит, base32 по пять знаков через дефис (удобно прочесть из журнала и набрать).</summary>
    public static string NewCode()
    {
        const string ALPHABET = "ABCDEFGHJKLMNPQRSTUVWXYZ23456789"; // без I, O, 0, 1: их путают
        Span<byte> bytes = stackalloc byte[CODE_BYTES];
        RandomNumberGenerator.Fill(bytes);
        StringBuilder code = new();
        int bits = 0;
        int buffer = 0;
        int written = 0;
        foreach (byte value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                code.Append(ALPHABET[(buffer >> (bits - 5)) & 31]);
                bits -= 5;
                buffer &= (1 << bits) - 1;
                if (++written % 5 == 0)
                {
                    code.Append('-');
                }
            }
        }

        if (bits > 0)
        {
            code.Append(ALPHABET[(buffer << (5 - bits)) & 31]);
        }

        return code.ToString().TrimEnd('-');
    }

    /// <summary>Приводит введённое к виду кода: без пробелов и дефисов, верхний регистр (код вводят руками, регистр не важен).</summary>
    public static string Normalize(string input)
    {
        ArgumentNullException.ThrowIfNull(input);
        StringBuilder builder = new(input.Length);
        foreach (char c in input)
        {
            if (c is not (' ' or '-' or '\t' or '\r' or '\n'))
            {
                builder.Append(char.ToUpperInvariant(c));
            }
        }

        return builder.ToString();
    }

    /// <summary>Хеш для хранения: SHA-256 от нормализованного кода, hex строчными.</summary>
    public static string Hash(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Normalize(code))));
}
