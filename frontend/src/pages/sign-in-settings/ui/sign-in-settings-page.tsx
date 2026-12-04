import { useQuery } from "@tanstack/react-query";
import { phoneSettingsQueries } from "@/entities/phone-settings";
import { pwnedPasswordSettingsQueries } from "@/entities/pwned-password-settings";
import { signInSettingsQueries } from "@/entities/sign-in-settings";
import { AdminSecondFactorCard } from "@/features/admin-second-factor-edit";
import { CodeSettingsEditor } from "@/features/code-settings-edit";
import { PhoneSettingsCard } from "@/features/phone-settings-edit";
import { ProjectMethodsCard } from "@/features/project-sign-in-edit";
import { PwnedPasswordCard } from "@/features/pwned-password-edit";
import { getErrorMessage } from "@/shared/api";
import { ErrorState, Loading } from "@/shared/ui";
import { UsageCard } from "./usage-card";

/**
 * «Вход и коды» (админ проекта, экраны 15 и 22 этапа 10): способы входа проекта, второй фактор для администраторов, расход кодов за сегодня, каналы и
 * защита от накрутки. Каждый блок грузится сам: нет плагина или прав у одного — остальные работают.
 */
export function SignInSettingsPage() {
  const methods = useQuery(signInSettingsQueries.methods());
  const usage = useQuery(signInSettingsQueries.usage());
  const codes = useQuery(signInSettingsQueries.codes());
  const secondFactor = useQuery(signInSettingsQueries.secondFactor());
  const pwned = useQuery(pwnedPasswordSettingsQueries.settings());
  const phone = useQuery(phoneSettingsQueries.settings());

  return (
    <div className="grid gap-4">
      <h1 className="text-3xl font-bold tracking-tight">Вход и коды</h1>
      {methods.isPending ? (
        <Loading />
      ) : methods.isError ? (
        <ErrorState
          message={getErrorMessage(methods.error, "Не удалось загрузить способы входа")}
        />
      ) : (
        <ProjectMethodsCard settings={methods.data} />
      )}
      {secondFactor.isPending ? (
        <Loading />
      ) : secondFactor.isError ? (
        <ErrorState
          message={getErrorMessage(
            secondFactor.error,
            "Не удалось загрузить требование второго фактора",
          )}
        />
      ) : (
        <AdminSecondFactorCard settings={secondFactor.data} />
      )}
      {usage.isPending ? (
        <Loading />
      ) : usage.isError ? (
        <ErrorState message={getErrorMessage(usage.error, "Не удалось загрузить расход кодов")} />
      ) : (
        <UsageCard usage={usage.data} />
      )}
      {codes.isPending ? (
        <Loading />
      ) : codes.isError ? (
        <ErrorState
          message={getErrorMessage(codes.error, "Не удалось загрузить настройки кодов")}
        />
      ) : (
        <CodeSettingsEditor
          key={JSON.stringify(codes.data)}
          settings={codes.data}
          methods={methods.data}
        />
      )}
      {phone.isPending ? (
        <Loading />
      ) : phone.isError ? (
        <ErrorState
          message={getErrorMessage(phone.error, "Не удалось загрузить настройки поля номера")}
        />
      ) : (
        <PhoneSettingsCard settings={phone.data} />
      )}
      {pwned.isPending ? (
        <Loading />
      ) : pwned.isError ? (
        <ErrorState
          message={getErrorMessage(pwned.error, "Не удалось загрузить настройку проверки паролей")}
        />
      ) : (
        <PwnedPasswordCard settings={pwned.data} />
      )}
    </div>
  );
}
