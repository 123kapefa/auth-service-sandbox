import { Button, Card, CardTitle } from "@/shared/ui";
import { useDataExport } from "../model/use-data-export";

const INCLUDED = [
  "профиль: телефон, почта, даты создания учётной записи и последнего входа",
  "способы входа: что включено, подписи и даты ключей доступа и приложений-аутентификаторов",
  "устройства, открытые сессии и история входов (время, IP, приложение)",
  "согласие на обработку данных: версия и дата",
  "приложения, роли и режимы",
  "записи журнала действий: что делали с вашим аккаунтом и что делали вы",
];

const EXCLUDED = [
  "пароль и коды (вход, восстановление), секреты аутентификаторов и ключей доступа — по ним можно войти от вашего имени",
  "токены и идентификаторы сессий — по той же причине",
  "данные других людей, например имена сотрудников в журнале",
  "данные внутри приложений проекта (заказы, документы) — их хранят сами приложения",
];

/**
 * «Мои данные» (152-ФЗ): кнопка скачивает JSON-файл со всем, что сервис знает о человеке, кроме секретов. Что входит и
 * что нет — в тексте и в самом файле (раздел about). Не чаще 5 раз в час: сервис ответит ошибкой с сообщением.
 */
export function DataExportCard() {
  const mutation = useDataExport();

  return (
    <Card aria-label="Мои данные">
      <div className="flex flex-wrap items-start gap-3">
        <div className="min-w-0 flex-[1_1_20rem]">
          <CardTitle className="mb-1">Мои данные</CardTitle>
          <p className="text-sm text-muted-foreground">
            Скачайте файл со всем, что сервис знает о вас: он собирается по вашей сессии и содержит
            только ваши данные. Выгрузка записывается в журнал действий; делать её можно не чаще 5
            раз в час.
          </p>
        </div>
        <div className="ml-auto">
          <Button disabled={mutation.isPending} onClick={() => mutation.mutate()}>
            {mutation.isPending ? "Готовим файл…" : "Скачать мои данные"}
          </Button>
        </div>
      </div>
      <div className="mt-4 grid gap-4 text-sm sm:grid-cols-2">
        <section aria-label="Что входит в файл">
          <h3 className="mb-1 font-semibold">Что входит</h3>
          <ul className="list-disc space-y-1 pl-5 text-muted-foreground">
            {INCLUDED.map((item) => (
              <li key={item}>{item}</li>
            ))}
          </ul>
        </section>
        <section aria-label="Что не входит в файл">
          <h3 className="mb-1 font-semibold">Что не входит и почему</h3>
          <ul className="list-disc space-y-1 pl-5 text-muted-foreground">
            {EXCLUDED.map((item) => (
              <li key={item}>{item}</li>
            ))}
          </ul>
        </section>
      </div>
    </Card>
  );
}
