import { useQuery } from "@tanstack/react-query";
import { subscriptionQueries } from "@/entities/event-subscription";
import { CreateSubscriptionButton } from "@/features/subscription-create";
import { SubscriptionActions } from "@/features/subscription-manage";
import { getErrorMessage } from "@/shared/api";
import { formatDateTime } from "@/shared/lib/format";
import { Badge, Card, CardTitle, EmptyState, ErrorState, Loading } from "@/shared/ui";

/**
 * Подписки сервисов на события пользователя и доступа (админ проекта): куда и какие события приходят (создан, заблокирован, роли,
 * доступ к приложению…), когда последний раз получилось доставить и чем кончился последний сбой. Ключ подписи виден только при создании
 * и перевыпуске: им получатель проверяет подпись каждого события.
 */
export function SubscriptionsPage() {
  const subscriptions = useQuery(subscriptionQueries.list());

  if (subscriptions.isPending) {
    return <Loading />;
  }

  if (subscriptions.isError) {
    return (
      <ErrorState message={getErrorMessage(subscriptions.error, "Не удалось загрузить подписки")} />
    );
  }

  return (
    <Card>
      <div className="mb-3 flex items-center justify-between gap-2">
        <div>
          <CardTitle className="mb-0">Подписки на события</CardTitle>
          <p className="text-sm text-muted-foreground">
            Сервис узнаёт о блокировке, смене ролей и доступа, создании и удалении пользователя без
            опроса сервиса входа.
          </p>
        </div>
        <CreateSubscriptionButton />
      </div>
      {subscriptions.data.length === 0 ? (
        <EmptyState>Подписок пока нет</EmptyState>
      ) : (
        <ul className="grid gap-3">
          {subscriptions.data.map((subscription) => (
            <li key={subscription.id} className="border border-border bg-background p-4">
              <div className="flex flex-wrap items-center gap-2">
                <span className="font-medium">{subscription.name}</span>
                <Badge variant={subscription.enabled ? "solid" : "warning"}>
                  {subscription.enabled ? "включена" : "выключена"}
                </Badge>
                <span className="ml-auto">
                  <SubscriptionActions subscription={subscription} />
                </span>
              </div>
              <p className="mt-1 font-mono text-sm break-all text-muted-foreground">
                {subscription.url}
              </p>
              <div className="mt-2 flex flex-wrap gap-1">
                {subscription.eventTypes.length === 0 ? (
                  <span className="text-xs text-muted-foreground">все события</span>
                ) : (
                  subscription.eventTypes.map((type) => <Badge key={type}>{type}</Badge>)
                )}
                {subscription.app ? (
                  <span className="text-xs text-muted-foreground">
                    · только приложение {subscription.app}
                  </span>
                ) : null}
              </div>
              <p className="mt-2 text-xs text-muted-foreground">
                Ключ версии {subscription.secretVersion}
                {subscription.lastSuccessAt
                  ? ` · доставлено ${formatDateTime(subscription.lastSuccessAt)}`
                  : " · ещё не доставлялось"}
              </p>
              {subscription.lastError ? (
                <p className="mt-1 text-xs text-destructive">
                  Последний сбой{" "}
                  {subscription.lastFailureAt ? formatDateTime(subscription.lastFailureAt) : ""}:{" "}
                  {subscription.lastError}
                </p>
              ) : null}
            </li>
          ))}
        </ul>
      )}
    </Card>
  );
}
