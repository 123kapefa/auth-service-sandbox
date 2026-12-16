import { useSearchParams } from "react-router";
import { Button } from "@/shared/ui";
import { invitationNotice } from "../model/messages";

/**
 * Итог входа по ссылке приглашения над содержимым кабинета. Главное — случай чужой открытой сессии: Keycloak молча входит под ней,
 * приглашение остаётся «ожидает», и без этого объяснения человек не понимает, почему ролей нет (20.3).
 */
export function InvitationResult({
  who,
  onLogout,
  loggingOut,
}: {
  who: string | null;
  onLogout: () => void;
  loggingOut: boolean;
}) {
  const [params] = useSearchParams();
  const notice = invitationNotice(params, who);
  if (!notice) {
    return null;
  }

  return (
    <div
      role={notice.kind === "error" ? "alert" : "status"}
      className={`mb-6 flex flex-wrap items-center gap-3 p-4 text-sm ${notice.kind === "error" ? "bg-danger-muted text-danger" : "bg-muted"}`}
    >
      <p className="flex-1">{notice.text}</p>
      {notice.canSwitchAccount && (
        <Button variant="outline" onClick={onLogout} disabled={loggingOut}>
          Выйти
        </Button>
      )}
    </div>
  );
}
