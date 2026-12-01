import { useState } from "react";
import { Button, Dialog, Input, Label } from "@/shared/ui";
import { useRequestAccountDeletion } from "../model/use-account-deletion";

/** Слово, которое нужно ввести: случайное нажатие не удалит аккаунт. */
export const CONFIRM_WORD = "УДАЛИТЬ";

/**
 * Окно «Удалить аккаунт?»: что произойдёт и сколько ждать, подтверждение вводом слова. Запрос уходит только когда слово введено
 * (сервер требует и явное подтверждение, и недавний вход).
 */
export function RequestDeletionDialog({
  graceDays,
  onClose,
}: {
  graceDays: number;
  onClose: () => void;
}) {
  const [word, setWord] = useState("");
  const mutation = useRequestAccountDeletion(onClose);
  const confirmed = word.trim().toUpperCase() === CONFIRM_WORD;

  return (
    <Dialog
      open
      onOpenChange={(open) => !open && onClose()}
      title="Удалить аккаунт?"
      description={`Аккаунт будет удалён через ${graceDays} дн. До этого срока вы можете передумать и отменить удаление.`}
    >
      <div className="mb-5 flex flex-col gap-1.5">
        <Label htmlFor="confirm-delete">Для подтверждения введите слово {CONFIRM_WORD}</Label>
        <Input
          id="confirm-delete"
          autoComplete="off"
          value={word}
          onChange={(event) => setWord(event.target.value)}
        />
      </div>
      <p className="mb-5 text-sm text-muted-foreground">
        Если вы вошли давно, сначала попросим войти заново.
      </p>
      <div className="flex flex-wrap gap-2">
        <Button
          variant="destructive"
          disabled={!confirmed || mutation.isPending}
          onClick={() => mutation.mutate()}
        >
          Удалить аккаунт
        </Button>
        <Button variant="outline" onClick={onClose}>
          Отмена
        </Button>
      </div>
    </Dialog>
  );
}
