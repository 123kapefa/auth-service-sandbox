import { useQuery } from "@tanstack/react-query";
import {
  retentionQueries,
  type RetentionPolicy,
  type RetentionRule,
  type RetentionSource,
} from "@/entities/retention";
import { getErrorMessage } from "@/shared/api";
import { formatDateTime } from "@/shared/lib/format";
import { Badge, Card, CardTitle, ErrorState, Loading } from "@/shared/ui";

const SOURCES: Record<RetentionSource, string> = {
  service: "Настройки сервиса",
  outbox: "Очередь событий",
  keycloak: "Keycloak",
};

/** «365 дн.» или «не удаляется» (срок выключен или неизвестен). */
function formatTerm(days: number | null): string {
  return days === null ? "не удаляется" : `${days} дн.`;
}

/** «Хранение данных» (админ проекта, право audit.view): сколько и где сервис хранит данные о людях и когда чистит. Только чтение. */
export function RetentionPage() {
  const policy = useQuery(retentionQueries.policy());

  return (
    <div className="grid gap-4">
      <h1 className="text-3xl font-bold tracking-tight">Хранение данных</h1>
      {policy.isPending ? (
        <Loading />
      ) : policy.isError ? (
        <ErrorState
          message={getErrorMessage(policy.error, "Не удалось загрузить сроки хранения")}
        />
      ) : (
        <PolicyCard policy={policy.data} />
      )}
    </div>
  );
}

function cleanupLabel(policy: RetentionPolicy): string {
  if (!policy.cleanupEnabled) {
    return "Фоновая очистка выключена: сроки ниже не применяются, данные накапливаются.";
  }

  const seconds = policy.runEverySeconds;
  if (seconds % 3600 === 0) {
    return `Фоновая очистка запускается раз в ${seconds / 3600} ч.`;
  }

  return seconds % 60 === 0
    ? `Фоновая очистка запускается раз в ${seconds / 60} мин.`
    : `Фоновая очистка запускается раз в ${seconds} с.`;
}

function PolicyCard({ policy }: { policy: RetentionPolicy }) {
  return (
    <Card>
      <CardTitle>Сроки хранения</CardTitle>
      <p className="mb-4 text-sm text-muted-foreground">
        {cleanupLabel(policy)} Сроки задаёт оператор в настройках сервиса (секция Retention и
        переменные окружения Retention__…), срок событий входа — настройка Keycloak; здесь они
        только показываются. Данные о последней очистке — за время работы этой копии сервиса.
      </p>
      <div className="overflow-x-auto">
        <table className="w-full text-left text-sm">
          <thead>
            <tr className="border-b border-border font-mono text-[11px] tracking-[0.14em] text-muted-foreground uppercase">
              <th className="py-2 pr-4 font-medium">Вид данных</th>
              <th className="py-2 pr-4 font-medium">Срок</th>
              <th className="py-2 pr-4 font-medium">Откуда срок</th>
              <th className="py-2 pr-4 font-medium">Последняя очистка</th>
            </tr>
          </thead>
          <tbody>
            {policy.rules.map((rule) => (
              <RuleRow key={rule.kind} rule={rule} />
            ))}
          </tbody>
        </table>
      </div>
    </Card>
  );
}

function RuleRow({ rule }: { rule: RetentionRule }) {
  return (
    <tr className="border-b border-border align-top last:border-b-0">
      <td className="py-3 pr-4">
        <div className="font-semibold">{rule.title}</div>
        <div className="mt-1 max-w-prose text-muted-foreground">{rule.description}</div>
      </td>
      <td className="py-3 pr-4 whitespace-nowrap">
        <Badge variant={rule.days === null ? "warning" : "default"}>{formatTerm(rule.days)}</Badge>
      </td>
      <td className="py-3 pr-4">{SOURCES[rule.source]}</td>
      <td className="py-3 pr-4">
        {rule.lastRunAt === null ? (
          <span className="text-muted-foreground">—</span>
        ) : (
          <>
            <div>{formatDateTime(rule.lastRunAt)}</div>
            <div className="text-muted-foreground">
              удалено {rule.lastDeleted ?? 0}, всего с запуска {rule.totalDeleted ?? 0}
            </div>
          </>
        )}
      </td>
    </tr>
  );
}
