/** GET /auth/projects — проект установки: код, название и адрес его админки. */
export interface InstallationProject {
  code: string;
  name: string;
  url: string;
}
