import { AxiosError, AxiosHeaders, type AxiosResponse } from "axios";
import { screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { apiClient } from "@/shared/api";
import { renderWithProviders } from "@/test/render";
import { DataExportCard } from "../ui/data-export-card";

const toast = vi.hoisted(() => ({ success: vi.fn(), error: vi.fn() }));
vi.mock("sonner", () => ({ toast }));

const FILE = '{"schemaVersion":1}';

function fileResponse(disposition?: string): AxiosResponse<Blob> {
  return {
    data: new Blob([FILE], { type: "application/json" }),
    status: 200,
    statusText: "OK",
    headers: disposition ? { "content-disposition": disposition } : {},
    config: { headers: new AxiosHeaders() },
  };
}

/** Ошибка скачивания: тело — файл (blob) с обычным ответом об ошибке. */
function failedDownload(status: number, code: string, message: string): AxiosError {
  const body = {
    result: null,
    isError: true,
    error: { type: "RATE_LIMIT", messages: [{ code, message }] },
  };
  const response: AxiosResponse<Blob> = {
    data: new Blob([JSON.stringify(body)], { type: "application/json" }),
    status,
    statusText: "",
    headers: {},
    config: { headers: new AxiosHeaders() },
  };
  return new AxiosError("Request failed", "ERR_BAD_REQUEST", undefined, undefined, response);
}

describe("DataExportCard", () => {
  let saved: { href: string; download: string }[];

  beforeEach(() => {
    toast.success.mockReset();
    toast.error.mockReset();
    saved = [];
    URL.createObjectURL = vi.fn(() => "blob:export");
    URL.revokeObjectURL = vi.fn();
    vi.spyOn(HTMLAnchorElement.prototype, "click").mockImplementation(function (
      this: HTMLAnchorElement,
    ) {
      saved.push({ href: this.href, download: this.download });
    });
  });

  afterEach(() => vi.restoreAllMocks());

  it("объясняет, что входит в файл и что нет", () => {
    renderWithProviders(<DataExportCard />);

    expect(screen.getByRole("button", { name: "Скачать мои данные" })).toBeInTheDocument();
    expect(screen.getByRole("region", { name: "Что входит в файл" })).toHaveTextContent("профиль");
    expect(screen.getByRole("region", { name: "Что не входит в файл" })).toHaveTextContent(
      "пароль и коды",
    );
    expect(screen.getByText(/не чаще 5 раз в час/)).toBeInTheDocument();
  });

  it("кнопка скачивает файл из /me/data-export под именем из ответа", async () => {
    const get = vi
      .spyOn(apiClient, "get")
      .mockResolvedValue(fileResponse('attachment; filename="my-data-2026-12-02.json"'));
    const timers = vi.spyOn(globalThis, "setTimeout");
    renderWithProviders(<DataExportCard />);

    await userEvent.click(screen.getByRole("button", { name: "Скачать мои данные" }));

    await waitFor(() => expect(saved).toHaveLength(1));
    expect(get).toHaveBeenCalledWith("/me/data-export", { responseType: "blob" });
    expect(saved[0]?.download).toBe("my-data-2026-12-02.json");
    expect(saved[0]?.href).toBe("blob:export");
    // Адрес файла отзывается не сразу (иначе Safari и старый Firefox обрывают скачивание), а по таймеру в 10 секунд.
    expect(URL.revokeObjectURL).not.toHaveBeenCalled();
    const revoke = timers.mock.calls.find(([, delay]) => delay === 10_000);
    expect(revoke).toBeDefined();
    (revoke?.[0] as () => void)();
    expect(URL.revokeObjectURL).toHaveBeenCalledWith("blob:export");
    expect(toast.success).toHaveBeenCalledWith("Файл сохранён: my-data-2026-12-02.json");
  });

  it("нет имени в ответе — имя с датой по умолчанию", async () => {
    vi.spyOn(apiClient, "get").mockResolvedValue(fileResponse());
    renderWithProviders(<DataExportCard />);

    await userEvent.click(screen.getByRole("button", { name: "Скачать мои данные" }));

    await waitFor(() => expect(saved).toHaveLength(1));
    expect(saved[0]?.download).toMatch(/^my-data-\d{4}-\d{2}-\d{2}\.json$/);
  });

  it("во время выгрузки кнопка занята — второй запрос не уходит", async () => {
    let finish: (value: AxiosResponse<Blob>) => void = () => undefined;
    const get = vi.spyOn(apiClient, "get").mockReturnValue(
      new Promise((resolve) => {
        finish = resolve;
      }),
    );
    renderWithProviders(<DataExportCard />);

    await userEvent.click(screen.getByRole("button", { name: "Скачать мои данные" }));

    const busy = await screen.findByRole("button", { name: "Готовим файл…" });
    expect(busy).toBeDisabled();
    finish(fileResponse('attachment; filename="my-data-2026-12-02.json"'));
    await waitFor(() => expect(saved).toHaveLength(1));
    expect(get).toHaveBeenCalledTimes(1);
  });

  it("лимит частоты: показывает сообщение сервиса, файл не сохраняется", async () => {
    vi.spyOn(apiClient, "get").mockRejectedValue(
      failedDownload(429, "auth.rate_limited", "Слишком много запросов. Повторите через 3000 с."),
    );
    renderWithProviders(<DataExportCard />);

    await userEvent.click(screen.getByRole("button", { name: "Скачать мои данные" }));

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith("Ошибка: скачать данные", {
        description: "Слишком много запросов. Повторите через 3000 с.",
      }),
    );
    expect(saved).toHaveLength(0);
    expect(screen.getByRole("button", { name: "Скачать мои данные" })).toBeEnabled();
  });
});
