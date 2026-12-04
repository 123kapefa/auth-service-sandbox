import { screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type * as SettingsModule from "@/entities/phone-settings";
import { type PhoneSettings } from "@/entities/phone-settings";
import { renderWithProviders } from "@/test/render";
import { PhoneSettingsCard } from "../ui/phone-settings-card";

const save = vi.hoisted(() => vi.fn());
vi.mock("@/entities/phone-settings", async (original) => {
  const actual = await original<typeof SettingsModule>();
  return { ...actual, phoneSettingsApi: { ...actual.phoneSettingsApi, save } };
});

const RU = { code: "RU", name: "Россия", dial: "7" };
const KZ = { code: "KZ", name: "Казахстан", dial: "7" };
const BY = { code: "BY", name: "Беларусь", dial: "375" };

const SETTINGS: PhoneSettings = {
  defaultCountry: "RU",
  countries: [RU, KZ],
  catalog: [RU, BY, KZ],
};

describe("PhoneSettingsCard", () => {
  beforeEach(() =>
    save
      .mockReset()
      .mockImplementation((defaultCountry: string) =>
        Promise.resolve({ ...SETTINGS, defaultCountry }),
      ),
  );

  it("страна по умолчанию — из таблицы стран, выбрана текущая", () => {
    renderWithProviders(<PhoneSettingsCard settings={SETTINGS} />);

    const country = screen.getByLabelText("Страна по умолчанию");
    expect(country).toHaveValue("RU");
    expect(screen.getAllByRole("option").map((option) => option.textContent)).toEqual([
      "Россия +7",
      "Беларусь +375",
      "Казахстан +7",
    ]);
  });

  it("выбор страны сразу уходит на сервер", async () => {
    const user = userEvent.setup();
    renderWithProviders(<PhoneSettingsCard settings={SETTINGS} />);

    await user.selectOptions(screen.getByLabelText("Страна по умолчанию"), "BY");

    expect(save).toHaveBeenCalledWith("BY");
  });

  it("страны поля — страны кодов; один код набора — плашка", () => {
    renderWithProviders(<PhoneSettingsCard settings={SETTINGS} />);

    expect(screen.getByText("Россия +7, Казахстан +7")).toBeInTheDocument();
    expect(screen.getByText(/плашкой без выбора/)).toBeInTheDocument();
    expect(screen.queryByRole("note")).not.toBeInTheDocument();
  });

  it("несколько кодов набора — без плашки", () => {
    renderWithProviders(<PhoneSettingsCard settings={{ ...SETTINGS, countries: [RU, BY] }} />);

    expect(screen.queryByText(/плашкой без выбора/)).not.toBeInTheDocument();
  });

  it("выбранной страны нет среди стран кодов — подсказка, какая страна первая", () => {
    renderWithProviders(<PhoneSettingsCard settings={{ ...SETTINGS, defaultCountry: "BY" }} />);

    expect(screen.getByRole("note")).toHaveTextContent("первой предлагается Россия +7");
  });
});
