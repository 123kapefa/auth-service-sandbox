import { useQuery } from "@tanstack/react-query";
import { projectAppQueries } from "@/entities/project-app";
import { CreateProjectAppButton } from "@/features/project-app-create";
import { EditWebUrlsButton } from "@/features/project-app-web-edit";
import { getErrorMessage } from "@/shared/api";
import { Badge, Card, CardTitle, EmptyState, ErrorState, Loading } from "@/shared/ui";

/**
 * Приложения проекта (админ проекта): код, название, адреса возврата после входа и роль по умолчанию. Создать
 * приложение и сменить адреса можно здесь; роли и права приложения — в его разделе.
 */
export function ProjectAppsPage() {
  const apps = useQuery(projectAppQueries.list());

  if (apps.isPending) {
    return <Loading />;
  }

  if (apps.isError) {
    return <ErrorState message={getErrorMessage(apps.error, "Не удалось загрузить приложения")} />;
  }

  return (
    <Card>
      <div className="mb-3 flex items-center justify-between gap-2">
        <div>
          <CardTitle className="mb-0">Приложения</CardTitle>
          <p className="text-sm text-muted-foreground">
            Приложение входит через сервис и получает свои роли и права. Создание и смена адресов
            требуют свежего входа.
          </p>
        </div>
        <CreateProjectAppButton />
      </div>
      {apps.data.length === 0 ? (
        <EmptyState>Приложений пока нет</EmptyState>
      ) : (
        <ul className="grid gap-3">
          {apps.data.map((app) => (
            <li key={app.code} className="border border-border bg-background p-4">
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-medium">{app.name}</span>
                <span className="font-mono text-sm text-muted-foreground">{app.code}</span>
                {app.defaultRole ? (
                  <Badge title="Роль по умолчанию">{app.defaultRole}</Badge>
                ) : null}
                <span className="ml-auto">
                  <EditWebUrlsButton app={app} />
                </span>
              </div>
              {app.webUrls.length === 0 ? (
                <p className="mt-2 text-xs text-muted-foreground">
                  адресов нет — войти в приложение пока нельзя
                </p>
              ) : (
                <ul className="mt-2 grid gap-1 font-mono text-xs">
                  {app.webUrls.map((url) => (
                    <li key={url}>{url}</li>
                  ))}
                </ul>
              )}
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
