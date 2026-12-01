import { screen, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as SettingsModule from "@/entities/consent-settings";
import { type ConsentSettings } from "@/entities/consent-settings";
import { renderWithProviders } from "@/test/render";
import { consentSettingsSchema, fromForm, isVersionChange, toForm } from "../model/schemas";
import { ConsentSettingsEditor } from "../ui/consent-settings-editor";

const save = vi.hoisted(() => vi.fn());
vi.mock("@/entities/consent-settings", async (original) => {
  const actual = await original<typeof SettingsModule>();
  return { ...actual, consentSettingsApi: { ...actual.consentSettingsApi, save } };
});

const SETTINGS: ConsentSettings = {
  enabled: true,
  version: "1",
  url: "https://example.com/privacy",
  text: null,
};

describe("форма согласия — как на сервере", () => {
  it("включено — версия и ссылка обязательны; ссылка только https; пределы длины", () => {
    const form = toForm(SETTINGS);
    const valid = (changes: Partial<typeof form>) =>
      consentSettingsSchema.safeParse({ ...form, ...changes }).success;
    expect(valid({})).toBe(true);
    expect(valid({ version: "" })).toBe(false);
    expect(valid({ url: "" })).toBe(false);
    expect(valid({ enabled: false, version: "", url: "" })).toBe(true);
    expect(valid({ url: "http://example.com/p" })).toBe(false);
    expect(valid({ url: "javascript:alert(1)" })).toBe(false);
    expect(valid({ version: "v".repeat(65) })).toBe(false);
    expect(valid({ version: "v".repeat(64) })).toBe(true);
    expect(valid({ text: "t".repeat(2001) })).toBe(false);
  });

  it("пустой текст уходит как null, пробелы по краям убираются", () => {
    expect(fromForm({ enabled: true, version: " 2 ", url: " https://a.b/c ", text: "  " })).toEqual(
      {
        enabled: true,
        version: "2",
        url: "https://a.b/c",
        text: null,
      },
    );
  });

  it("смена версии при включённом согласии — «заново»; первая версия и выключенное — нет", () => {
    expect(isVersionChange(SETTINGS, { ...SETTINGS, version: "2" })).toBe(true);
    expect(isVersionChange(SETTINGS, { ...SETTINGS, url: "https://x.y/z" })).toBe(false);
    expect(isVersionChange(SETTINGS, { ...SETTINGS, version: "2", enabled: false })).toBe(false);
    expect(isVersionChange({ ...SETTINGS, version: "" }, SETTINGS)).toBe(false);
  });
});

describe("ConsentSettingsEditor", () => {
  beforeEach(() =>
    save
      .mockReset()
      .mockImplementation((changes: object) => Promise.resolve({ ...SETTINGS, ...changes })),
  );

  it("предупреждение о новой версии видно сразу; без изменений «Сохранить» недоступна", () => {
    renderWithProviders(<ConsentSettingsEditor settings={SETTINGS} />);

    expect(
      screen.getByText(/Смена версии заставит всех пользователей согласиться заново/),
    ).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Сохранить" })).toBeDisabled();
  });

  it("поменяли ссылку и текст — сохраняется сразу, без вопроса", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConsentSettingsEditor settings={SETTINGS} />);

    await user.clear(screen.getByLabelText("Ссылка на документ"));
    await user.type(screen.getByLabelText("Ссылка на документ"), "https://example.com/new");
    await user.type(screen.getByLabelText("Текст согласия"), "Согласен");
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(save).toHaveBeenCalledWith({
      enabled: true,
      version: "1",
      url: "https://example.com/new",
      text: "Согласен",
    });
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
  });

  it("сменили версию — сначала вопрос «согласиться заново», сохраняется после подтверждения", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConsentSettingsEditor settings={SETTINGS} />);

    await user.clear(screen.getByLabelText("Версия документа"));
    await user.type(screen.getByLabelText("Версия документа"), "2");
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText(/согласиться заново/)).toBeInTheDocument();
    expect(save).not.toHaveBeenCalled();

    await user.click(within(dialog).getByRole("button", { name: "Сменить версию" }));
    expect(save).toHaveBeenCalledWith({ ...SETTINGS, version: "2" });
  });

  it("отмена в вопросе — ничего не уходит", async () => {
    const user = userEvent.setup();
    renderWithProviders(<ConsentSettingsEditor settings={SETTINGS} />);

    await user.clear(screen.getByLabelText("Версия документа"));
    await user.type(screen.getByLabelText("Версия документа"), "2");
    await user.click(screen.getByRole("button", { name: "Сохранить" }));
    await user.click(
      within(await screen.findByRole("dialog")).getByRole("button", { name: "Отмена" }),
    );

    expect(save).not.toHaveBeenCalled();
  });

  it("включено без версии и ссылки — ошибки у полей, на сервер не уходит", async () => {
    const user = userEvent.setup();
    renderWithProviders(
      <ConsentSettingsEditor settings={{ enabled: false, version: "", url: "", text: null }} />,
    );

    await user.click(screen.getByRole("checkbox", { name: "Спрашивать согласие" }));
    await user.click(screen.getByRole("button", { name: "Сохранить" }));

    expect(await screen.findByText("Укажите версию документа")).toBeInTheDocument();
    expect(screen.getByText("Укажите ссылку на документ")).toBeInTheDocument();
    expect(save).not.toHaveBeenCalled();
  });
});
