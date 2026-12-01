// @vitest-environment jsdom
import { act, cleanup, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AuthServiceError, type AuthClient, type Me } from "../index.js";
import { AuthProvider, useAuth } from "../react.js";

afterEach(cleanup);

const me: Me = { id: "u1", phone: null, activeMode: "customer", roles: [], availableModes: [], permissions: ["orders.view"] };

const unauthenticated = () =>
  new AuthServiceError({
    status: 401,
    messages: [{ code: "auth.unauthorized", message: "Войдите", invalidField: null }],
    type: "AUTHENTICATION",
    behavior: "Permanent",
  });

function fakeClient(overrides: Partial<AuthClient> = {}): AuthClient {
  return {
    loginUrl: (options) => `https://auth.example.com/auth/login?return_to=${options?.returnTo ?? ""}`,
    me: vi.fn(async () => me),
    refresh: vi.fn(),
    logout: vi.fn(async () => undefined),
    modes: vi.fn(),
    switchMode: vi.fn(),
    request: vi.fn(),
    ...overrides,
  };
}

function Probe() {
  const auth = useAuth();
  return (
    <div>
      <span data-testid="status">{auth.status}</span>
      <span data-testid="can">{String(auth.can("orders.view"))}</span>
      <button onClick={() => auth.login({ returnTo: "/back" })}>login</button>
      <button onClick={() => void auth.logout()}>logout</button>
    </div>
  );
}

describe("AuthProvider / useAuth", () => {
  it("загружает пользователя и отдаёт права", async () => {
    render(
      <AuthProvider client={fakeClient()}>
        <Probe />
      </AuthProvider>,
    );

    expect(screen.getByTestId("status").textContent).toBe("loading");
    await waitFor(() => expect(screen.getByTestId("status").textContent).toBe("authenticated"));
    expect(screen.getByTestId("can").textContent).toBe("true");
  });

  it("401 — unauthenticated; login ведёт на страницу входа", async () => {
    const navigate = vi.fn();
    const client = fakeClient({ me: vi.fn(async () => Promise.reject(unauthenticated())) });
    render(
      <AuthProvider client={client} navigate={navigate}>
        <Probe />
      </AuthProvider>,
    );

    await waitFor(() => expect(screen.getByTestId("status").textContent).toBe("unauthenticated"));
    act(() => screen.getByText("login").click());

    expect(navigate).toHaveBeenCalledWith("https://auth.example.com/auth/login?return_to=/back");
  });

  it("сбой сервиса — status error, не unauthenticated", async () => {
    const client = fakeClient({ me: vi.fn(async () => Promise.reject(new TypeError("offline"))) });
    render(
      <AuthProvider client={client}>
        <Probe />
      </AuthProvider>,
    );

    await waitFor(() => expect(screen.getByTestId("status").textContent).toBe("error"));
  });

  it("logout сбрасывает состояние", async () => {
    const client = fakeClient();
    render(
      <AuthProvider client={client}>
        <Probe />
      </AuthProvider>,
    );
    await waitFor(() => expect(screen.getByTestId("status").textContent).toBe("authenticated"));

    act(() => screen.getByText("logout").click());

    await waitFor(() => expect(screen.getByTestId("status").textContent).toBe("unauthenticated"));
    expect(client.logout).toHaveBeenCalled();
  });

  it("useAuth вне провайдера бросает понятную ошибку", () => {
    const spy = vi.spyOn(console, "error").mockImplementation(() => undefined);
    expect(() => render(<Probe />)).toThrow(/AuthProvider/);
    spy.mockRestore();
  });
});
