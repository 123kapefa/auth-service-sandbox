import { useQuery } from "@tanstack/react-query";
import { useParams } from "react-router";
import { useManagedApp } from "@/entities/admin-session";
import {
  formatInvitationAddress,
  INVITATION_STATUS_LABELS,
  invitationQueries,
  type InvitationStatus,
} from "@/entities/invitation";
import { CreateInvitationButton } from "@/features/invitation-create";
import { InvitationActions } from "@/features/invitation-manage";
import { getErrorMessage } from "@/shared/api";
import { formatDateTime } from "@/shared/lib/format";
import { Badge, Card, EmptyState, ErrorState, Loading } from "@/shared/ui";

const variantOf = (status: InvitationStatus) =>
  status === "accepted" ? "solid" : status === "pending" ? "default" : "warning";

/** Приглашения сотрудников в приложение: кого, в какие роли, до какого срока, что с ними стало. */
export function AppInvitationsPage() {
  const { clientId = "" } = useParams();
  const app = useManagedApp(clientId);
  const query = useQuery({ ...invitationQueries.list(clientId), enabled: app !== null });

  if (!app) {
    return <ErrorState message="Это приложение вам не подчинено." />;
  }

  return (
    <div className="grid gap-4">
      <div className="flex items-center justify-between">
        <p className="text-sm text-muted-foreground">
          Ссылку сервис не рассылает — её показывают один раз при создании, передайте человеку сами.
        </p>
        <CreateInvitationButton clientId={clientId} />
      </div>
      <Card className="overflow-x-auto p-0">
        {query.isPending ? (
          <Loading />
        ) : query.isError ? (
          <ErrorState message={getErrorMessage(query.error, "Не удалось загрузить приглашения")} />
        ) : query.data.length === 0 ? (
          <EmptyState>Приглашений ещё нет</EmptyState>
        ) : (
          <table className="w-full text-sm">
            <thead className="text-left font-mono text-[11px] tracking-[0.1em] text-muted-foreground uppercase">
              <tr className="border-b-2 border-primary">
                <th className="px-4 py-2 font-medium">Кому</th>
                <th className="px-4 py-2 font-medium">Роли</th>
                <th className="px-4 py-2 font-medium">Статус</th>
                <th className="px-4 py-2 font-medium">Действует до</th>
                <th className="px-4 py-2 font-medium">Пригласил</th>
                <th className="px-4 py-2" />
              </tr>
            </thead>
            <tbody>
              {query.data.map((invitation) => (
                <tr
                  key={invitation.id}
                  className="border-b border-border last:border-0 hover:bg-muted/50"
                >
                  <td className="px-4 py-2 font-mono">{formatInvitationAddress(invitation)}</td>
                  <td className="px-4 py-2">{invitation.roles.join(", ")}</td>
                  <td className="px-4 py-2">
                    <Badge variant={variantOf(invitation.status)}>
                      {INVITATION_STATUS_LABELS[invitation.status]}
                    </Badge>
                  </td>
                  <td className="px-4 py-2">{formatDateTime(invitation.expiresAt)}</td>
                  <td className="px-4 py-2">{invitation.invitedByName ?? "—"}</td>
                  <td className="px-4 py-2">
                    <InvitationActions invitation={invitation} />
                  </td>
                </tr>
              ))}
            </tbody>
          </table>
        )}
      </Card>
    </div>
  );
}
