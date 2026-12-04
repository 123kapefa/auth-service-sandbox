/** Проверка паролей по базам утечек (GET /auth/admin/pwned-password-settings). */
export interface PwnedPasswordSettings {
  enabled: boolean;
  /** Сервис проверки не отключён в Keycloak (закрытая сеть): false — пароли не проверяются, что ни включай. */
  available: boolean;
}
