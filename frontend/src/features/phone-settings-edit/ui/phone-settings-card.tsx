import { type PhoneCountry, type PhoneSettings } from "@/entities/phone-settings";
import { Card, CardTitle, Label } from "@/shared/ui";
import { useSavePhoneSettings } from "../model/use-save-phone-settings";

const select =
  "h-10 w-full max-w-xs border border-border bg-background px-3 text-sm focus-visible:border-primary focus-visible:shadow-hard focus-visible:outline-none disabled:opacity-50";

const title = (country: PhoneCountry) => `${country.name} +${country.dial}`;

/**
 * Поле номера на страницах входа: страна по умолчанию — какую страну поле предлагает первой. Разрешённые страны отдельно не
 * настраиваются: это страны кодов проекта (поле «Страны» в настройках кодов), в другую страну код не уйдёт и номер не сменить. Если в списке одна
 * страна (точнее, один код набора) — поле показывает её неизменяемой плашкой. Выбор сохраняется сразу.
 */
export function PhoneSettingsCard({ settings }: { settings: PhoneSettings }) {
  const mutation = useSavePhoneSettings();
  const effective = settings.countries.find((country) => country.code === settings.defaultCountry);
  const first = settings.countries[0];

  return (
    <Card aria-label="Поле номера">
      <CardTitle className="mb-1">Телефон</CardTitle>
      <p className="mb-4 text-sm text-muted-foreground">
        В поле «телефон или почта» код страны выбирается отдельно, номер форматируется сразу при
        вводе. Здесь — какую страну предлагать первой.
      </p>
      <div className="grid gap-1.5">
        <Label htmlFor="phone-default-country">Страна по умолчанию</Label>
        <select
          id="phone-default-country"
          className={select}
          value={settings.defaultCountry}
          disabled={mutation.isPending}
          onChange={(event) => mutation.mutate(event.target.value)}
        >
          {settings.catalog.map((country) => (
            <option key={country.code} value={country.code}>
              {title(country)}
            </option>
          ))}
        </select>
      </div>
      <p className="mt-4 text-sm" id="phone-countries">
        Страны поля номера: <strong>{settings.countries.map(title).join(", ")}</strong>
        {settings.countries.length > 0 && new Set(settings.countries.map((c) => c.dial)).size === 1
          ? " — один код набора, в поле он показывается плашкой без выбора."
          : "."}
      </p>
      <p className="mt-1 text-sm text-muted-foreground">
        Список — это страны кодов (поле «Страны» в настройках кодов ниже, коды без «+»): на номер
        другой страны код не отправить, поэтому поле её не предлагает, а смена номера такой номер не
        принимает. Войти по уже существующему номеру любой страны по-прежнему можно.
      </p>
      {first && !effective && (
        <p className="mt-3 text-sm text-muted-foreground" role="note">
          Выбранной страны нет среди стран кодов: на страницах входа первой предлагается{" "}
          {title(first)}. Добавьте её код в поле «Страны» настроек кодов или выберите другую.
        </p>
      )}
    </Card>
  );
}
