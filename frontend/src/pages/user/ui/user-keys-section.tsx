import { type UserDetail } from "@/entities/user";
import { formatDateTime } from "@/shared/lib/format";
import { Badge, Card, CardTitle } from "@/shared/ui";

/**
 * «Ключи доступа и коды восстановления» в карточке (16.4): чтобы поддержка видела, чем человек может войти и что у него
 * осталось для восстановления. Только подписи, даты и число оставшихся кодов — ни Id, ни публичных ключей, ни самих кодов.
 */
export function UserKeysSection({ user }: { user: UserDetail }) {
  const passkeys = user.passkeys ?? [];
  const codes = user.recoveryCodes ?? null;

  return (
    <Card aria-label="Ключи доступа и коды восстановления">
      <CardTitle className="mb-1">Ключи доступа и коды восстановления</CardTitle>
      <p className="mb-4 text-sm text-muted-foreground">
        Названия дал сам человек. Админ видит их, но не меняет; самих кодов и ключей сервис не
        хранит.
      </p>
      <dl className="grid gap-x-6 gap-y-2 text-sm sm:grid-cols-[13rem_minmax(0,1fr)]">
        <dt className="text-muted-foreground">Ключи доступа</dt>
        <dd>
          {passkeys.length === 0 ? (
            "нет"
          ) : (
            <ul className="grid gap-1">
              {passkeys.map((key, index) => (
                <li key={`${key.createdAt}-${index}`} className="break-words">
                  {/* Подпись дал человек: может быть длинной без пробелов или пустой (тогда — без названия). */}
                  <span className="break-words">{key.label?.trim() || "без названия"}</span>
                  <span className="text-muted-foreground">
                    {" "}
                    · с {formatDateTime(key.createdAt)}
                  </span>
                </li>
              ))}
            </ul>
          )}
        </dd>
        <dt className="text-muted-foreground">Коды восстановления</dt>
        <dd className="flex flex-wrap items-center gap-2">
          {codes === null ? (
            "нет"
          ) : (
            <>
              {codes.remaining === null ? (
                <span>осталось неизвестно</span>
              ) : (
                <span>
                  осталось {codes.remaining}
                  {codes.total !== null && ` из ${codes.total}`}
                </span>
              )}
              {codes.remaining === 0 && <Badge variant="warning">закончились</Badge>}
              <span className="text-muted-foreground">
                · набор от {formatDateTime(codes.createdAt)}
              </span>
            </>
          )}
        </dd>
      </dl>
    </Card>
  );
}
