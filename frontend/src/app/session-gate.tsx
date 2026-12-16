import { useSuspenseQuery } from "@tanstack/react-query";
import { accessOf, adminSessionQueries } from "@/entities/admin-session";
import { projectListQueries } from "@/entities/project-list";
import { NoAccessPage } from "@/pages/no-access";
import { AppShell } from "@/widgets/app-shell";

/**
 * Сессия есть (401 уже увёл на вход): управлять нечем — «нет доступа», иначе каркас с разделами. Во входе сотрудников так же: сотрудник без прав в проекте «Сотрудники»
 * видит «Нет доступа» со списком проектов, где права могут быть (20.8, ADR 0039); пустой каркас ему не показываем.
 */
export function SessionGate() {
  const { data: session } = useSuspenseQuery(adminSessionQueries.me());
  const { data: installation } = useSuspenseQuery(projectListQueries.list());
  return accessOf(session).any ? (
    <AppShell session={session} />
  ) : (
    <NoAccessPage activeMode={session.activeMode} staff={installation?.staff ?? false} />
  );
}
