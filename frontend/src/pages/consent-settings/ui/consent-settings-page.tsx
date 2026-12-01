import { useQuery } from "@tanstack/react-query";
import { consentSettingsQueries } from "@/entities/consent-settings";
import { ConsentSettingsEditor } from "@/features/consent-settings-edit";
import { getErrorMessage } from "@/shared/api";
import { ErrorState, Loading } from "@/shared/ui";

/** «Согласие» (админ проекта, право sign-in.manage): настройки согласия на обработку персональных данных. */
export function ConsentSettingsPage() {
  const settings = useQuery(consentSettingsQueries.settings());

  return (
    <div className="grid gap-4">
      <h1 className="text-3xl font-bold tracking-tight">Согласие</h1>
      {settings.isPending ? (
        <Loading />
      ) : settings.isError ? (
        <ErrorState
          message={getErrorMessage(settings.error, "Не удалось загрузить настройки согласия")}
        />
      ) : (
        <ConsentSettingsEditor key={JSON.stringify(settings.data)} settings={settings.data} />
      )}
    </div>
  );
}
