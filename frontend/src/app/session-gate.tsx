import { useSuspenseQuery } from "@tanstack/react-query";
import { accessOf, adminSessionQueries } from "@/entities/admin-session";
import { projectListQueries } from "@/entities/project-list";
import { NoAccessPage } from "@/pages/no-access";
import { AppShell } from "@/widgets/app-shell";

/**
 * Сессия есть (401 уже увёл на вход): управлять нечем — «нет доступа», иначе каркас с разделами. Исключение — вход сотрудников (список проектов есть):
 * там каждому сотруднику показывают весь список, права проверит сам проект (ADR 0039).
 */
export function SessionGate() {
  const { data: session } = useSuspenseQuery(adminSessionQueries.me());
  const { data: installation } = useSuspenseQuery(projectListQueries.list());
  return accessOf(session).any || installation?.staff ? (
    <AppShell session={session} />
  ) : (
    <NoAccessPage activeMode={session.activeMode} />
  );
}
