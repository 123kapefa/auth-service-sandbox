import { type PwnedPasswordSettings } from "@/entities/pwned-password-settings";
import { Badge, Card, CardTitle } from "@/shared/ui";
import { useSavePwnedPasswordSettings } from "../model/use-save-pwned-password-settings";

/**
 * Проверка паролей по базам утечек (Have I Been Pwned): при установке и смене пароля сервер входа сверяет его с известными
 * утечками, наружу уходит только короткая часть хеша. Переключатель сохраняется сразу.
 */
export function PwnedPasswordCard({ settings }: { settings: PwnedPasswordSettings }) {
  const mutation = useSavePwnedPasswordSettings();

  return (
    <Card aria-label="Проверка паролей по базам утечек">
      <CardTitle className="mb-1">Пароли и утечки</CardTitle>
      <p className="mb-4 text-sm text-muted-foreground">
        Пароль, найденный в известных утечках, нельзя будет установить или сменить на него. Вход по
        уже существующему паролю это не меняет. Если сервис проверки недоступен, пароль принимается.
      </p>
      <label className="flex flex-wrap items-center gap-2.5 text-sm">
        <input
          type="checkbox"
          aria-label="Проверять пароли по базам утечек"
          checked={settings.enabled}
          disabled={mutation.isPending}
          onChange={(event) => mutation.mutate(event.target.checked)}
        />
        <span>Проверять пароли по базам утечек (отправляется только короткая часть хеша)</span>
        <Badge variant={settings.enabled ? "solid" : "warning"}>
          {settings.enabled ? "включено" : "выключено"}
        </Badge>
      </label>
      {!settings.available && (
        <p className="mt-3 text-sm text-muted-foreground" role="note">
          Сервис проверки отключён в настройках сервера входа (закрытая сеть): пароли не
          проверяются, что бы ни стояло здесь.
        </p>
      )}
    </Card>
  );
}
