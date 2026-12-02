import { describe, expect, it } from "vitest";
import { toPhoneLogin } from "../phone";

describe("toPhoneLogin", () => {
  it.each([
    ["79990000001", "79990000001"],
    ["+79990000001", "79990000001"],
    ["+7 (999) 000-00-01", "79990000001"],
    ["8 999 000 00 01", "79990000001"],
    ["9990000001", "79990000001"],
    ["+44 20 7946 0958", "442079460958"],
  ])("«%s» → %s", (input, expected) => {
    expect(toPhoneLogin(input)).toBe(expected);
  });

  it.each(["", "   ", "abc123", "12345", "+7 999", "customer@sandbox.test", "7999000000112345678"])(
    "«%s» — не номер",
    (input) => {
      expect(toPhoneLogin(input)).toBeNull();
    },
  );
});
