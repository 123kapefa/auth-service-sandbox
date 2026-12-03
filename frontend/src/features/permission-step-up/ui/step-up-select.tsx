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
 * по умолчанию 5) или второй фактор. Приложение объявляет минимум в своём коде, админ может только усилить: «задано
 * приложением» и «усилено админом» показаны раздельно, итог — максимум из двух. «Не усиливать» снимает усиление админа
 * (объявленное приложением остаётся). Ниже объявленного выбрать нельзя. Новый уровень попадает в токен после его обновления.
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
  const admin = permission.stepUpAdmin;

  return (
    <div className="mt-2 grid gap-1">
      <Label htmlFor={id} className="text-xs text-muted-foreground">
        Подтверждение
      </Label>
      <select
        id={id}
        className={selectClass}
        value={admin}
        disabled={mutation.isPending}
        onChange={(event) =>
          mutation.mutate({ name: permission.name, level: event.target.value as StepUpLevel })
        }
      >
        {STEP_UP_LEVELS.map((level) => (
          <option
            key={level}
            value={level}
            disabled={level !== "none" && stepUpRank(level) < stepUpRank(declared)}
          >
            {level === "none" ? "Не усиливать" : STEP_UP_LABELS[level]}
          </option>
        ))}
      </select>
      <p id={`${id}-declared`} className="text-xs text-muted-foreground">
        Задано приложением:{" "}
        {declared === "none" ? "ничего" : STEP_UP_LABELS[declared].toLowerCase()}
      </p>
      <p id={`${id}-admin`} className="text-xs text-muted-foreground">
        Усилено админом: {admin === "none" ? "нет" : STEP_UP_LABELS[admin].toLowerCase()}
        {permission.stepUp !== "none" &&
          ` · итог: ${STEP_UP_LABELS[permission.stepUp].toLowerCase()}`}
      </p>
    </div>
  );
}
