import { type InstallationProject } from "@/entities/project-list";
import { ADMIN_BASE } from "@/shared/config/routes";
import { Card, CardTitle } from "@/shared/ui";

/**
 * Проекты установки на входе сотрудников (ADR 0039): список показан всем сотрудникам целиком. Ссылка ведёт в админку проекта на его адресе;
 * вход там — без пароля (общий вход сотрудников), а есть ли права, скажет сам проект.
 */
export function ProjectsCard({ projects }: { projects: InstallationProject[] }) {
  return (
    <Card>
      <CardTitle>Проекты</CardTitle>
      {projects.length === 0 ? (
        <p className="text-sm text-muted-foreground">В установке пока нет проектов.</p>
      ) : (
        <ul className="grid gap-3">
          {projects.map((project) => (
            <li key={project.code}>
              <a
                href={`${project.url.replace(/\/$/, "")}${ADMIN_BASE}/`}
                className="font-medium underline-offset-2 hover:underline"
              >
                {project.name}
              </a>
              <div className="text-xs text-muted-foreground">{project.code}</div>
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
