/** GET /auth/projects — проект установки: код, название и адрес его админки. */
/** GET /auth/projects: список и признак «это вход сотрудников» (общая админка: «Команда», проекты). */
export interface InstallationProjects {
  projects: InstallationProject[];
  staff: boolean;
}

export interface InstallationProject {
  code: string;
  name: string;
  url: string;
}
