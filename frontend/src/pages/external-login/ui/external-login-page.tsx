import { useQuery } from "@tanstack/react-query";
import { useEffect, useState } from "react";
import {
  externalLoginQueries,
  type ExternalLoginProvider,
  providerLabel,
} from "@/entities/external-login";
import {
  ConfigureExternalLoginButton,
  ToggleExternalLoginButton,
} from "@/features/external-login-edit";
import { getErrorMessage } from "@/shared/api";
import { formatDateTime } from "@/shared/lib/format";
import { notifyError } from "@/shared/lib/notify";
import { Badge, Button, Card, CardTitle, EmptyState, ErrorState, Loading } from "@/shared/ui";

/**
 * Внешний вход (админ проекта): Яндекс ID — Client ID, секрет (только на запись: видно «задан», последние 4 знака и дату), адрес возврата для кабинета провайдера,
 * включить и выключить. Изменения требуют свежего входа.
 */
export function ExternalLoginPage() {
  const providers = useQuery(externalLoginQueries.list());

  if (providers.isPending) {
    return <Loading />;
  }

  if (providers.isError) {
    return (
      <ErrorState message={getErrorMessage(providers.error, "Не удалось загрузить внешний вход")} />
    );
  }

  return (
    <Card>
      <div className="mb-3">
        <CardTitle className="mb-0">Внешний вход</CardTitle>
        <p className="text-sm text-muted-foreground">
          Вход через другой сервис. Секрет вводится один раз и больше не показывается. Изменения
          требуют свежего входа.
        </p>
      </div>
      {providers.data.length === 0 ? (
        <EmptyState>Провайдеров пока нет</EmptyState>
      ) : (
        <ul className="grid gap-3">
          {providers.data.map((provider) => (
            <ProviderItem key={provider.alias} provider={provider} />
          ))}
        </ul>
      )}
    </Card>
  );
}

function ProviderItem({ provider }: { provider: ExternalLoginProvider }) {
  return (
    <li className="border border-border bg-background p-4">
      <div className="flex flex-wrap items-center gap-2">
        <span className="font-medium">{providerLabel(provider.alias)}</span>
        {provider.enabled ? (
          <Badge variant="solid">включён</Badge>
        ) : provider.configured ? (
          <Badge variant="warning">выключен</Badge>
        ) : (
          <Badge>не настроен</Badge>
        )}
        <span className="ml-auto flex gap-2">
          <ConfigureExternalLoginButton provider={provider} />
          <ToggleExternalLoginButton provider={provider} />
        </span>
      </div>
      <dl className="mt-3 grid gap-1 text-sm">
        <div className="flex flex-wrap gap-x-2">
          <dt className="text-muted-foreground">Client ID</dt>
          <dd className="font-mono">{provider.clientId ?? "не задан"}</dd>
        </div>
        <div className="flex flex-wrap gap-x-2">
          <dt className="text-muted-foreground">Секрет</dt>
          <dd>{secretText(provider)}</dd>
        </div>
      </dl>
      <CallbackUrl url={provider.callbackUrl} provider={providerLabel(provider.alias)} />
    </li>
  );
}

function secretText(provider: ExternalLoginProvider): string {
  if (!provider.secretSet) {
    return "не задан";
  }

  const hint = provider.secretHint ? ` · …${provider.secretHint}` : "";
  const at = provider.secretUpdatedAt
    ? ` · изменён ${formatDateTime(provider.secretUpdatedAt)}`
    : "";
  return `задан${hint}${at}`;
}

function CallbackUrl({ url, provider }: { url: string; provider: string }) {
  const [copied, setCopied] = useState(false);
  useEffect(() => {
    if (!copied) {
      return undefined;
    }

    const timer = setTimeout(() => setCopied(false), 2000);
    return () => clearTimeout(timer);
  }, [copied]);

  const copy = async () => {
    try {
      await navigator.clipboard.writeText(url);
      setCopied(true);
    } catch (error) {
      notifyError("скопировать адрес", error);
    }
  };

  return (
    <div className="mt-3 grid gap-1">
      <p className="text-xs text-muted-foreground">
        Адрес возврата — укажите его в кабинете провайдера (Redirect URI):
      </p>
      <div className="flex flex-wrap items-center gap-2">
        <code className="font-mono text-xs break-all">{url}</code>
        <Button size="sm" variant="outline" onClick={copy}>
          {copied ? "Скопировано" : "Скопировать"}
        </Button>
        <span role="status" className="sr-only">
          {copied ? `Адрес возврата для ${provider} скопирован` : ""}
        </span>
      </div>
    </div>
  );
}
