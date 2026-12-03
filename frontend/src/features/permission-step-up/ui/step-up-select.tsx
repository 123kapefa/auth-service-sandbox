import {
  type AppPermission,
  STEP_UP_LABELS,
  STEP_UP_LEVELS,
  type StepUpLevel,
  stepUpRank,
} from "@/entities/app-catalog";
import { Label } from "@/shared/ui";
import { useSetStepUp } from "../model/use-set-step-up";

const selectClass =
  "h-9 border border-border bg-background px-2 text-sm focus-visible:border-primary focus-visible:shadow-hard focus-visible:outline-none disabled:opacity-60";

/**
 * «Подтверждение»: что нужно человеку перед действием по этому праву — ничего, свежий вход (не старше нескольких минут,
 * по умолчанию 5) или второй фактор. Приложение объявляет минимум в своём коде; здесь можно только усилить — ниже
 * объявленного уровни недоступны. Итог — максимум из двух; новый уровень попадает в токен после его обновления.
 */
export function StepUpSelect({
  clientId,
  permission,
}: {
  clientId: string;
  permission: AppPermission;
}) {
  const mutation = useSetStepUp(clientId);
  const id = `step-up-${permission.name}`;
  const declared = permission.stepUpDeclared;

  return (
    <div className="mt-2 grid gap-1">
      <Label htmlFor={id} className="text-xs text-muted-foreground">
        Подтверждение
      </Label>
      <select
        id={id}
        className={selectClass}
        value={permission.stepUp}
        disabled={mutation.isPending}
        onChange={(event) =>
          mutation.mutate({ name: permission.name, level: event.target.value as StepUpLevel })
        }
      >
        {STEP_UP_LEVELS.map((level) => (
          <option key={level} value={level} disabled={stepUpRank(level) < stepUpRank(declared)}>
            {STEP_UP_LABELS[level]}
          </option>
        ))}
      </select>
      <p className="text-xs text-muted-foreground">
        {declared === "none"
          ? "Перед действием человек подтверждает вход: свежий вход или второй фактор."
          : `Приложение требует не ниже «${STEP_UP_LABELS[declared].toLowerCase()}» — ниже опустить нельзя, можно только усилить.`}
      </p>
    </div>
  );
}
