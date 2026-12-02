/**
 * Номер, введённый человеком, — в виде логина: только цифры, без «+» (79990000001). Правила — как у сервера и плагина входа
 * (PhoneNumbers / PhoneNormalizer): 8XXXXXXXXXX → 7XXXXXXXXXX, 10 цифр → 7 + номер, от 10 до 15 цифр. Не номер — null.
 */
export function toPhoneLogin(input: string): string | null {
  if (!/^[+\d\s()-]+$/.test(input.trim())) {
    return null;
  }

  let digits = input.replace(/\D/g, "");
  if (digits.length === 11 && digits.startsWith("8")) {
    digits = `7${digits.slice(1)}`;
  } else if (digits.length === 10) {
    digits = `7${digits}`;
  }

  return digits.length >= 10 && digits.length <= 15 ? digits : null;
}
